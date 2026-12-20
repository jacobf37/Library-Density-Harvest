// Density Harvest library for LANDIS-II: cutting density cohorts down to a stand-level
// residual basal area.

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.Library.HarvestManagement;
using Landis.Library.SiteHarvest;
using Landis.SpatialModeling;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Landis.Library.DensityHarvest
{
    /// <summary>The order in which eligible cohorts are cut toward the target.</summary>
    public enum RemovalOrder
    {
        /// <summary>Largest DBH first, down until the target is met (thinning from above).</summary>
        FromLargest,
        /// <summary>Smallest DBH first, up until the target is met (thinning from below).</summary>
        FromSmallest,
        /// <summary>The same fraction of trees from every eligible cohort.</summary>
        Proportional
    }

    //-------------------------------------------------------------------------

    /// <summary>The cutting parameters of a density prescription.</summary>
    public class DensityCuttingParameters
    {
        /// <summary>Stand basal area (m2/ha) to leave, over the stand's active area.</summary>
        public double ResidualBasalArea = 0;
        public RemovalOrder Order = RemovalOrder.FromLargest;
        /// <summary>Share (0-1) of the cut trees' foliage, branches and tops left on site.</summary>
        public double SlashFraction = 0;
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Cuts eligible density cohorts until the stand's basal area is down to a residual.
    /// The removal the stand needs, (stand BA - residual) x stand area, is shared among the
    /// sites the prescription cuts in proportion to their eligible basal area, each capped at
    /// what it has; a site's share is then taken in the prescription's removal order.
    /// </summary>
    public class DensityCohortCutter
        : ICohortCutter, IStandAwareCutter, Landis.Library.DensityCohorts.IDisturbance
    {
        private readonly DbhCohortSelector selector;
        private readonly DensityCuttingParameters parameters;

        private Stand currentStand;
        private string prescriptionName;
        private DensityStats standBefore;
        private DensityStats standBefore1in;
        public const float OneInch = 2.54f;
        private double standTarget;                         // m2 to remove from the stand
        private Dictionary<Location, double> siteTargets;   // m2 per cut site
        private double removedBasalArea;                    // m2 removed so far in this stand
        private double slashAdded;                          // g/m2 summed over cut sites
        private Dictionary<ISpecies, double> removedBySpecies;
        private int treesRemoved;

        private Dictionary<Cohort, int> cuts;               // trees to cut at the current site
        private CohortCounts cohortCounts;

        public ICohortSelector CohortSelector { get { return selector; } }
        public DbhCohortSelector DbhSelector { get { return selector; } }
        public DensityCuttingParameters Parameters { get { return parameters; } }
        public ExtensionType Type { get; private set; }
        public ActiveSite CurrentSite { get; private set; }

        public DensityCohortCutter(DbhCohortSelector selector,
                                   DensityCuttingParameters parameters,
                                   ExtensionType extensionType)
        {
            this.selector = selector;
            this.parameters = parameters;
            Type = extensionType;
        }

        //---------------------------------------------------------------------

        /// <summary>Eligible cohorts at a site (the site's own cohort objects).</summary>
        private List<Cohort> EligibleCohorts(ActiveSite site)
        {
            List<Cohort> eligible = new List<Cohort>();
            SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
            if (siteCohorts == null)
                return eligible;
            foreach (ISpecies species in siteCohorts.SpeciesWithCohorts)
                foreach (Cohort cohort in siteCohorts.CohortList(species))
                    if (cohort.Treenumber > 0 && selector.Selects(cohort))
                        eligible.Add(cohort);
            return eligible;
        }

        private static double TotalBasalArea(IEnumerable<Cohort> cohorts)
        {
            double ba = 0;
            foreach (Cohort c in cohorts)
                ba += DensityMetrics.CohortBasalArea(c, c.Treenumber);
            return ba;
        }

        //---------------------------------------------------------------------

        void IStandAwareCutter.BeginStand(Stand stand, IList<ActiveSite> sitesToCut)
        {
            currentStand = stand;
            prescriptionName = stand.PrescriptionName;
            standBefore = DensityMetrics.Stand(stand);
            standBefore1in = DensityMetrics.Compute(stand, stand.ActiveArea, OneInch);
            standTarget = Math.Max(0.0, standBefore.BasalArea - parameters.ResidualBasalArea) * stand.ActiveArea;
            removedBasalArea = 0;
            slashAdded = 0;
            treesRemoved = 0;
            removedBySpecies = new Dictionary<ISpecies, double>();

            //  Share the stand's removal among the sites, by eligible basal area, capped at
            //  each site's eligible basal area; what a capped site cannot give goes to the rest.
            siteTargets = new Dictionary<Location, double>();
            Dictionary<Location, double> eligibleBA = new Dictionary<Location, double>();
            foreach (ActiveSite site in sitesToCut)
                eligibleBA[site.Location] = TotalBasalArea(EligibleCohorts(site));

            double remaining = standTarget;
            List<Location> open = eligibleBA.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
            foreach (Location loc in eligibleBA.Keys)
                siteTargets[loc] = 0;
            while (remaining > 1e-9 && open.Count > 0)
            {
                double openBA = open.Sum(loc => eligibleBA[loc] - siteTargets[loc]);
                if (openBA <= 1e-12)
                    break;
                double fraction = Math.Min(1.0, remaining / openBA);
                List<Location> stillOpen = new List<Location>();
                double given = 0;
                foreach (Location loc in open)
                {
                    double room = eligibleBA[loc] - siteTargets[loc];
                    double share = room * fraction;
                    siteTargets[loc] += share;
                    given += share;
                    if (eligibleBA[loc] - siteTargets[loc] > 1e-12)
                        stillOpen.Add(loc);
                }
                remaining -= given;
                open = stillOpen;
                if (fraction < 1.0)
                    break;  // proportional shares meet the target exactly
            }
        }

        //---------------------------------------------------------------------

        void IStandAwareCutter.EndStand(Stand stand)
        {
            DensityStats after = DensityMetrics.Stand(stand);
            StandLog.Record(new StandHarvestRecord
            {
                Time = Model.Core.CurrentTime,
                Prescription = prescriptionName,
                Stand = (int)stand.MapCode,
                Hectares = stand.ActiveArea,
                Order = parameters.Order,
                ResidualTarget = parameters.ResidualBasalArea,
                SlashFraction = parameters.SlashFraction,
                Before = standBefore,
                After = after,
                Before1in = standBefore1in,
                After1in = DensityMetrics.Compute(stand, stand.ActiveArea, OneInch),
                TargetRemoval = standTarget / stand.ActiveArea,
                Removed = removedBasalArea / stand.ActiveArea,
                TreesRemoved = treesRemoved,
                SlashAdded = slashAdded,
                RemovedBySpecies = removedBySpecies.ToDictionary(kv => kv.Key.Name, kv => kv.Value / stand.ActiveArea)
            });
            currentStand = null;
            siteTargets = null;
        }

        //---------------------------------------------------------------------

        /// <summary>Cuts a site toward its share of the stand's removal.</summary>
        public void Cut(ActiveSite site, CohortCounts cohortCounts)
        {
            CurrentSite = site;
            this.cohortCounts = cohortCounts;
            cohortCounts.Reset();

            double target;
            if (siteTargets == null || !siteTargets.TryGetValue(site.Location, out target))
            {
                //  Not called through a stand (no BeginStand): bring this site to the residual.
                DensityStats s = DensityMetrics.Site(site);
                target = Math.Max(0.0, s.BasalArea - parameters.ResidualBasalArea) * DensityMetrics.CellHectares;
            }
            if (target <= 0)
                return;

            cuts = PlanCuts(EligibleCohorts(site), target, parameters.Order);
            if (cuts.Count == 0)
                return;

            SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
            siteCohorts.ReduceOrKillDensityCohorts(this);
            cuts = null;
        }

        //---------------------------------------------------------------------

        /// <summary>
        /// Trees to cut from each cohort to remove a basal area (m2 per cell).
        /// </summary>
        public static Dictionary<Cohort, int> PlanCuts(List<Cohort> eligible, double target, RemovalOrder order)
        {
            Dictionary<Cohort, int> plan = new Dictionary<Cohort, int>();
            if (target <= 0 || eligible.Count == 0)
                return plan;

            if (order == RemovalOrder.Proportional)
            {
                double eligibleBA = TotalBasalArea(eligible);
                if (eligibleBA <= 0)
                    return plan;
                double fraction = Math.Min(1.0, target / eligibleBA);
                foreach (Cohort c in eligible)
                {
                    int trees = (int)Math.Round(c.Treenumber * fraction);
                    if (trees > 0)
                        plan[c] = Math.Min(trees, c.Treenumber);
                }
                return plan;
            }

            IEnumerable<Cohort> ordered = order == RemovalOrder.FromLargest
                ? eligible.OrderByDescending(c => c.Diameter)
                : eligible.OrderBy(c => c.Diameter);
            double remaining = target;
            foreach (Cohort c in ordered)
            {
                double perTree = DensityMetrics.CohortBasalArea(c, 1);
                if (perTree <= 0)
                    continue;
                double cohortBA = perTree * c.Treenumber;
                if (cohortBA <= remaining)
                {
                    plan[c] = c.Treenumber;
                    remaining -= cohortBA;
                }
                else
                {
                    int trees = (int)Math.Round(remaining / perTree);
                    if (trees > 0)
                    {
                        plan[c] = trees;
                        remaining -= perTree * trees;
                    }
                    break;
                }
                if (remaining <= 0)
                    break;
            }
            return plan;
        }

        //---------------------------------------------------------------------

        /// <summary>Trees to remove from a cohort at the current site.</summary>
        int Landis.Library.DensityCohorts.IDisturbance.ReduceOrKillMarkedCohort(Landis.Library.DensityCohorts.ICohort cohort)
        {
            Cohort c = cohort as Cohort;
            int trees;
            if (c == null || cuts == null || !cuts.TryGetValue(c, out trees) || trees <= 0)
                return 0;
            trees = Math.Min(trees, c.Treenumber);

            double ba = DensityMetrics.CohortBasalArea(c, trees);
            removedBasalArea += ba;
            treesRemoved += trees;
            double sp;
            removedBySpecies.TryGetValue(c.Species, out sp);
            removedBySpecies[c.Species] = sp + ba;
            cohortCounts.IncrementCount(c.Species);

            if (parameters.SlashFraction > 0)
                slashAdded += DeadBiomass.AddHarvestSlash(CurrentSite, c, trees, parameters.SlashFraction);
            return trees;
        }
    }
}
