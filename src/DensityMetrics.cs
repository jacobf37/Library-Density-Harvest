// Density Harvest library for LANDIS-II: stand density metrics of density cohorts.

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.SpatialModeling;
using System;
using System.Collections.Generic;

namespace Landis.Library.DensityHarvest
{
    /// <summary>The density metrics a ranking, requirement or target can use.</summary>
    public enum DensityMetric
    {
        BasalArea,        // m2/ha
        RelativeDensity,  // Reineke relative density (stocking): sum of cohort SDI / species MaxSDI
        QMD,              // quadratic mean diameter, cm
        SDI,              // Reineke stand density index, trees/ha at 25.4 cm
        TreesPerHectare
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Density of a site or stand, per hectare. Built by adding cohorts, then dividing by the
    /// area they stand on.
    /// </summary>
    public struct DensityStats
    {
        /// <summary>Basal area, m2/ha.</summary>
        public double BasalArea;
        /// <summary>Trees per hectare.</summary>
        public double TreesPerHectare;
        /// <summary>Reineke stand density index (summation form), trees/ha at 25.4 cm.</summary>
        public double SDI;
        /// <summary>Reineke relative density: sum over cohorts of SDI / species MaxSDI.</summary>
        public double RelativeDensity;

        /// <summary>Quadratic mean diameter, cm (0 with no trees).</summary>
        public double QMD
        {
            get
            {
                return TreesPerHectare > 0
                    ? Math.Sqrt(BasalArea / TreesPerHectare / DensityMetrics.BasalAreaPerCm2)
                    : 0;
            }
        }

        public double this[DensityMetric metric]
        {
            get
            {
                switch (metric)
                {
                    case DensityMetric.BasalArea: return BasalArea;
                    case DensityMetric.RelativeDensity: return RelativeDensity;
                    case DensityMetric.QMD: return QMD;
                    case DensityMetric.SDI: return SDI;
                    default: return TreesPerHectare;
                }
            }
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Stand density metrics computed live from the density cohorts ("Succession.DensityCohorts"),
    /// with the same formulas as Density Succession (Library-Density-Cohort SiteVars). Species of
    /// SpType 3 are left out, as the succession leaves them out of relative density.
    /// </summary>
    public static class DensityMetrics
    {
        /// <summary>Basal area (m2) of one tree per cm2 of DBH squared: pi / 40000.</summary>
        public const double BasalAreaPerCm2 = Math.PI / 40000.0;

        private static ISiteVar<ISiteCohorts> cohorts;
        private static ICore core;

        public static void Initialize(ICore modelCore)
        {
            core = modelCore;
            cohorts = modelCore.GetSiteVar<ISiteCohorts>("Succession.DensityCohorts");
            if (cohorts == null)
                throw new InvalidOperationException("Density Harvest needs Density Succession (site variable Succession.DensityCohorts)");
        }

        /// <summary>The density cohorts at a site, or null.</summary>
        public static SiteCohorts SiteCohorts(ActiveSite site)
        {
            return cohorts[site] as SiteCohorts;
        }

        /// <summary>Hectares in one cell.</summary>
        public static double CellHectares { get { return core.CellArea; } }

        /// <summary>True for cohorts that count toward stand density (not SpType 3).</summary>
        public static bool CountsTowardDensity(ICohort cohort)
        {
            return SpeciesParameters.SpeciesDensity.AllSpecies[cohort.Species.Index].SpType != 3;
        }

        /// <summary>Basal area of a cohort, m2 per cell.</summary>
        public static double CohortBasalArea(ICohort cohort, int trees)
        {
            double d = cohort.Diameter;
            return BasalAreaPerCm2 * d * d * trees;
        }

        /// <summary>
        /// What some trees of a cohort add to a metric, summed over the cell (m2, or the per
        /// hectare value times the cell's hectares). Basal area, SDI and RelativeDensity only.
        /// </summary>
        public static double CohortAmount(ICohort cohort, int trees, DensityMetric metric)
        {
            if (metric == DensityMetric.BasalArea)
                return CohortBasalArea(cohort, trees);
            if (!CountsTowardDensity(cohort))
                return 0;
            if (metric == DensityMetric.SDI)
                return trees * Math.Pow(cohort.Diameter / 25.4, 1.605);
            if (metric == DensityMetric.RelativeDensity)
                return Landis.Library.DensityCohorts.SiteVars.CohortRD(cohort, trees) * CellHectares;
            throw new ArgumentException("No cohort amount for " + metric);
        }

        /// <summary>Sums of a site's cohorts, per cell (divide by area later).</summary>
        private static void AddSite(ref DensityStats sums, ActiveSite site, float minDbh)
        {
            SiteCohorts siteCohorts = SiteCohorts(site);
            if (siteCohorts == null)
                return;
            double ha = CellHectares;
            foreach (ISpecies species in siteCohorts.SpeciesWithCohorts)
            {
                foreach (Cohort cohort in siteCohorts.CohortList(species))
                {
                    if (cohort.Treenumber <= 0 || !CountsTowardDensity(cohort) || cohort.Diameter < minDbh)
                        continue;
                    sums.BasalArea += CohortBasalArea(cohort, cohort.Treenumber);
                    sums.TreesPerHectare += cohort.Treenumber;
                    sums.SDI += cohort.Treenumber * Math.Pow(cohort.Diameter / 25.4, 1.605);
                    //  CohortRD is already per hectare; weight it by the cell's area
                    sums.RelativeDensity += Landis.Library.DensityCohorts.SiteVars.CohortRD(cohort) * ha;
                }
            }
        }

        /// <summary>Density of a set of sites over an area (ha).</summary>
        public static DensityStats Compute(IEnumerable<ActiveSite> sites, double hectares, float minDbh = 0)
        {
            DensityStats s = new DensityStats();
            foreach (ActiveSite site in sites)
                AddSite(ref s, site, minDbh);
            if (hectares > 0)
            {
                s.BasalArea /= hectares;
                s.TreesPerHectare /= hectares;
                s.SDI /= hectares;
                s.RelativeDensity /= hectares;
            }
            return s;
        }

        /// <summary>Density of one site, per hectare.</summary>
        public static DensityStats Site(ActiveSite site)
        {
            return Compute(new ActiveSite[] { site }, CellHectares);
        }

        /// <summary>Density of a stand over its active area, per hectare.</summary>
        public static DensityStats Stand(Landis.Library.HarvestManagement.Stand stand)
        {
            return Compute(stand, stand.ActiveArea);
        }

        /// <summary>Reads a metric name as used in prescriptions.</summary>
        public static bool TryParse(string name, out DensityMetric metric)
        {
            switch (name)
            {
                case "BasalArea": metric = DensityMetric.BasalArea; return true;
                case "RelativeDensity":
                case "Stocking": metric = DensityMetric.RelativeDensity; return true;
                case "QMD": metric = DensityMetric.QMD; return true;
                case "SDI": metric = DensityMetric.SDI; return true;
                case "TreesPerHectare": metric = DensityMetric.TreesPerHectare; return true;
            }
            metric = DensityMetric.BasalArea;
            return false;
        }
    }
}
