// Density Harvest library for LANDIS-II: cutting density cohorts down to a stand-level
// residual (basal area, relative density or SDI).

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.Library.HarvestManagement;
using Landis.Library.SiteHarvest;
using Landis.Library.Succession;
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
        /// <summary>Stand basal area (m2/ha) to leave, over the stand's active area, or null.</summary>
        public double? ResidualBasalArea = null;
        /// <summary>Relative density (share of MaxSDI) to leave, or null.</summary>
        public double? ResidualRelativeDensity = null;
        /// <summary>SDI (trees/ha at 25.4 cm) to leave, or null.</summary>
        public double? ResidualSDI = null;
        public RemovalOrder Order = RemovalOrder.FromLargest;
        /// <summary>Share (0-1) of the cut trees' foliage, branches and tops left on site.</summary>
        public double SlashFraction = 0;
        /// <summary>Species cut only when the others cannot meet the residual (may be empty).</summary>
        public HashSet<ISpecies> CutLast = new HashSet<ISpecies>();
        /// <summary>
        /// Species whose seedlings are killed on the prescription's sites and that cannot
        /// establish there in the timestep of the harvest, or null.
        /// </summary>
        public List<ISpecies> Herbicide = null;

        /// <summary>
        /// The residuals to meet, all of them. With none given, the residual is no basal area.
        /// </summary>
        /// <param name="maxSDI">
        /// MaxSDI of the stand's forest type: the relative density residual is then an SDI, that
        /// share of it. Null to use the species MaxSDI values.
        /// </param>
        public List<KeyValuePair<DensityMetric, double>> Residuals(double? maxSDI)
        {
            List<KeyValuePair<DensityMetric, double>> list = new List<KeyValuePair<DensityMetric, double>>();
            if (ResidualBasalArea.HasValue)
                list.Add(new KeyValuePair<DensityMetric, double>(DensityMetric.BasalArea, ResidualBasalArea.Value));
            if (ResidualRelativeDensity.HasValue && maxSDI.HasValue)
                list.Add(new KeyValuePair<DensityMetric, double>(DensityMetric.SDI, ResidualRelativeDensity.Value * maxSDI.Value));
            else if (ResidualRelativeDensity.HasValue)
                list.Add(new KeyValuePair<DensityMetric, double>(DensityMetric.RelativeDensity, ResidualRelativeDensity.Value));
            if (ResidualSDI.HasValue)
                list.Add(new KeyValuePair<DensityMetric, double>(DensityMetric.SDI, ResidualSDI.Value));
            if (list.Count == 0)
                list.Add(new KeyValuePair<DensityMetric, double>(DensityMetric.BasalArea, 0));
            return list;
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Cuts eligible density cohorts until the stand is down to its residuals (basal area,
    /// relative density, SDI; with several, until every one is met). For each residual, the
    /// removal the stand needs, (stand value - residual) x stand area, is shared among the
    /// sites the prescription cuts in proportion to what is eligible there, each capped at
    /// what it has; a site's share is then taken in the prescription's removal order. Species
    /// listed in CutLast get a share only of what the other species in the stand cannot give.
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
        private Landis.Library.DensityCohorts.OldForestStand oldForestBefore;
        public const float OneInch = 2.54f;
        private List<KeyValuePair<DensityMetric, double>> residuals;   // for the current stand
        private ForestType forestType;                      // of the current stand before cutting, or null
        private double? standBasalAreaTarget;               // m2 to remove from the stand, if basal area has a residual
        //  amounts to remove per cut site: [residual], from the other species and from CutLast species
        private Dictionary<Location, double[]> siteTargets;
        private Dictionary<Location, double[]> siteTargetsLast;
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
        private List<Cohort> EligibleCohorts(ActiveSite site, bool cutLast)
        {
            List<Cohort> eligible = new List<Cohort>();
            SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
            if (siteCohorts == null)
                return eligible;
            foreach (ISpecies species in siteCohorts.SpeciesWithCohorts)
                foreach (Cohort cohort in siteCohorts.CohortList(species))
                    if (parameters.CutLast.Contains(species) == cutLast && cohort.Treenumber > 0 && selector.Selects(cohort))
                        eligible.Add(cohort);
            return eligible;
        }

        private static double Total(IEnumerable<Cohort> cohorts, DensityMetric metric)
        {
            double total = 0;
            foreach (Cohort c in cohorts)
                total += DensityMetrics.CohortAmount(c, c.Treenumber, metric);
            return total;
        }

        /// <summary>
        /// Shares a removal among sites by what is eligible, capped at each site's eligible
        /// amount; what a capped site cannot give goes to the rest. Returns what is left over.
        /// </summary>
        private static double Share(double removal, Dictionary<Location, double> eligible,
                                    Dictionary<Location, double[]> targets, int index)
        {
            double remaining = removal;
            List<Location> open = eligible.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
            while (remaining > 1e-9 && open.Count > 0)
            {
                double openAmount = open.Sum(loc => eligible[loc] - targets[loc][index]);
                if (openAmount <= 1e-12)
                    break;
                double fraction = Math.Min(1.0, remaining / openAmount);
                List<Location> stillOpen = new List<Location>();
                double given = 0;
                foreach (Location loc in open)
                {
                    double room = eligible[loc] - targets[loc][index];
                    double share = room * fraction;
                    targets[loc][index] += share;
                    given += share;
                    if (eligible[loc] - targets[loc][index] > 1e-12)
                        stillOpen.Add(loc);
                }
                remaining -= given;
                open = stillOpen;
                if (fraction < 1.0)
                    return 0;  // proportional shares meet the target exactly
            }
            return remaining;
        }

        /// <summary>Sets siteTargets and siteTargetsLast for the sites, from the density they start with.</summary>
        private void SetTargets(DensityStats before, double hectares, IEnumerable<ActiveSite> sitesForType,
                                IEnumerable<ActiveSite> sitesToCut)
        {
            forestType = ForestTypes.Of(sitesForType);
            residuals = parameters.Residuals(forestType != null ? forestType.MaxSDI : null);
            standBasalAreaTarget = null;
            siteTargets = new Dictionary<Location, double[]>();
            siteTargetsLast = new Dictionary<Location, double[]>();
            Dictionary<Location, List<Cohort>> first = new Dictionary<Location, List<Cohort>>();
            Dictionary<Location, List<Cohort>> last = new Dictionary<Location, List<Cohort>>();
            foreach (ActiveSite site in sitesToCut)
            {
                siteTargets[site.Location] = new double[residuals.Count];
                siteTargetsLast[site.Location] = new double[residuals.Count];
                first[site.Location] = EligibleCohorts(site, false);
                last[site.Location] = parameters.CutLast.Count > 0 ? EligibleCohorts(site, true) : new List<Cohort>();
            }
            for (int i = 0; i < residuals.Count; i++)
            {
                DensityMetric metric = residuals[i].Key;
                double removal = Math.Max(0.0, before[metric] - residuals[i].Value) * hectares;
                if (metric == DensityMetric.BasalArea)
                    standBasalAreaTarget = removal;
                double left = Share(removal, first.ToDictionary(kv => kv.Key, kv => Total(kv.Value, metric)), siteTargets, i);
                if (parameters.CutLast.Count > 0)
                    Share(left, last.ToDictionary(kv => kv.Key, kv => Total(kv.Value, metric)), siteTargetsLast, i);
            }
        }

        //---------------------------------------------------------------------

        void IStandAwareCutter.BeginStand(Stand stand, IList<ActiveSite> sitesToCut)
        {
            currentStand = stand;
            prescriptionName = stand.PrescriptionName;
            standBefore = DensityMetrics.Stand(stand);
            standBefore1in = DensityMetrics.Compute(stand, stand.ActiveArea, OneInch);
            oldForestBefore = OldForestStands.Of(stand);
            removedBasalArea = 0;
            slashAdded = 0;
            treesRemoved = 0;
            removedBySpecies = new Dictionary<ISpecies, double>();
            SetTargets(standBefore, stand.ActiveArea, stand, sitesToCut);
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
                ResidualTarget = residuals[0].Key == DensityMetric.BasalArea ? residuals[0].Value : (double?)null,
                ResidualSDI = parameters.ResidualSDI,
                ResidualRD = parameters.ResidualRelativeDensity,
                ForestType = forestType != null ? forestType.Name : "",
                ForestTypeMaxSDI = forestType != null ? forestType.MaxSDI : null,
                SlashFraction = parameters.SlashFraction,
                Before = standBefore,
                After = after,
                Before1in = standBefore1in,
                After1in = DensityMetrics.Compute(stand, stand.ActiveArea, OneInch),
                OldForestBefore = oldForestBefore,
                OldForestAfter = OldForestStands.Of(stand),
                TargetRemoval = standBasalAreaTarget / stand.ActiveArea,
                Removed = removedBasalArea / stand.ActiveArea,
                TreesRemoved = treesRemoved,
                SlashAdded = slashAdded,
                RemovedBySpecies = removedBySpecies.ToDictionary(kv => kv.Key.Name, kv => kv.Value / stand.ActiveArea)
            });
            currentStand = null;
            siteTargets = null;
            siteTargetsLast = null;
        }

        //---------------------------------------------------------------------

        /// <summary>
        /// Kills every seedling of the Herbicide species at a site and keeps them from
        /// establishing there this timestep.
        /// </summary>
        private void ApplyHerbicide(ActiveSite site)
        {
            SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
            if (siteCohorts != null)
                foreach (ISpecies species in parameters.Herbicide)
                    siteCohorts.KillSeedlings(species);
            Reproduction.PreventEstablishment(new Planting.SpeciesList(parameters.Herbicide, Model.Core.Species), site);
        }

        //---------------------------------------------------------------------

        /// <summary>Cuts a site toward its share of the stand's removal.</summary>
        public void Cut(ActiveSite site, CohortCounts cohortCounts)
        {
            CurrentSite = site;
            this.cohortCounts = cohortCounts;
            cohortCounts.Reset();

            //  Like planting, on every site of the prescription, even if nothing is cut there
            if (parameters.Herbicide != null)
                ApplyHerbicide(site);

            bool alone = siteTargets == null || !siteTargets.ContainsKey(site.Location);
            if (alone)
            {
                //  Not called through a stand (no BeginStand): bring this site to the residuals.
                ActiveSite[] thisSite = new ActiveSite[] { site };
                SetTargets(DensityMetrics.Site(site), DensityMetrics.CellHectares, thisSite, thisSite);
            }
            cuts = PlanCuts(EligibleCohorts(site, false), residuals, siteTargets[site.Location], parameters.Order);
            if (parameters.CutLast.Count > 0)
                foreach (KeyValuePair<Cohort, int> cut in PlanCuts(EligibleCohorts(site, true), residuals,
                                                                   siteTargetsLast[site.Location], parameters.Order))
                    cuts[cut.Key] = cut.Value;
            if (alone)
            {
                siteTargets = null;
                siteTargetsLast = null;
            }
            if (cuts.Count == 0)
                return;

            SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
            siteCohorts.ReduceOrKillDensityCohorts(this);
            cuts = null;
        }

        //---------------------------------------------------------------------

        /// <summary>
        /// Trees to cut from each cohort to remove an amount of each residual's metric (m2 for
        /// basal area, per hectare values times cell hectares for the others). Cutting goes on
        /// until every amount is removed.
        /// </summary>
        public static Dictionary<Cohort, int> PlanCuts(List<Cohort> eligible,
                                                       List<KeyValuePair<DensityMetric, double>> residuals,
                                                       double[] targets, RemovalOrder order)
        {
            Dictionary<Cohort, int> plan = new Dictionary<Cohort, int>();
            if (eligible.Count == 0 || targets.All(t => t <= 0))
                return plan;

            if (order == RemovalOrder.Proportional)
            {
                double fraction = 0;
                for (int i = 0; i < targets.Length; i++)
                {
                    double total = Total(eligible, residuals[i].Key);
                    if (targets[i] > 0 && total > 0)
                        fraction = Math.Max(fraction, Math.Min(1.0, targets[i] / total));
                }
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
            double[] remaining = (double[])targets.Clone();
            foreach (Cohort c in ordered)
            {
                double[] perTree = new double[remaining.Length];
                bool wholeCohort = false;
                double treesNeeded = 0;
                for (int i = 0; i < remaining.Length; i++)
                {
                    perTree[i] = DensityMetrics.CohortAmount(c, 1, residuals[i].Key);
                    if (remaining[i] <= 0 || perTree[i] <= 0)
                        continue;
                    if (perTree[i] * c.Treenumber <= remaining[i])
                        wholeCohort = true;
                    treesNeeded = Math.Max(treesNeeded, remaining[i] / perTree[i]);
                }
                if (treesNeeded <= 0)
                    continue;
                int trees = wholeCohort ? c.Treenumber : Math.Min(c.Treenumber, (int)Math.Round(treesNeeded));
                if (trees > 0)
                    plan[c] = trees;
                if (!wholeCohort)
                    break;
                for (int i = 0; i < remaining.Length; i++)
                    remaining[i] -= perTree[i] * trees;
                if (remaining.All(r => r <= 0))
                    break;
            }
            return plan;
        }

        //---------------------------------------------------------------------

        /// <summary>
        /// Basal area (m2/ha of the stand's active area) this cutter would remove if every active
        /// site in the stand were cut now. Changes no cohorts.
        /// </summary>
        public double PlannedBasalArea(Stand stand)
        {
            if (!(stand.ActiveArea > 0))
                return 0;
            List<ActiveSite> sites = new List<ActiveSite>(stand);
            SetTargets(DensityMetrics.Stand(stand), stand.ActiveArea, sites, sites);
            double total = 0;
            foreach (ActiveSite site in sites)
            {
                foreach (KeyValuePair<Cohort, int> cut in PlanCuts(EligibleCohorts(site, false), residuals,
                                                                   siteTargets[site.Location], parameters.Order))
                    total += DensityMetrics.CohortBasalArea(cut.Key, cut.Value);
                if (parameters.CutLast.Count > 0)
                    foreach (KeyValuePair<Cohort, int> cut in PlanCuts(EligibleCohorts(site, true), residuals,
                                                                       siteTargetsLast[site.Location], parameters.Order))
                        total += DensityMetrics.CohortBasalArea(cut.Key, cut.Value);
            }
            siteTargets = null;
            siteTargetsLast = null;
            return total / stand.ActiveArea;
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
