// Density Harvest library for LANDIS-II: forest types with their own MaxSDI.

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.Library.HarvestManagement;
using Landis.SpatialModeling;
using System.Collections.Generic;

namespace Landis.Library.DensityHarvest
{
    /// <summary>One line of the ForestTypes table.</summary>
    public class ForestType
    {
        public string Name { get; private set; }
        /// <summary>Trees/ha at 25.4 cm, or null to use the species MaxSDI values.</summary>
        public double? MaxSDI { get; private set; }
        /// <summary>The species must have more than this share (0-1) of the basal area.</summary>
        public double MinimumShare { get; private set; }
        /// <summary>The type's species, or null for the Other type.</summary>
        public HashSet<ISpecies> Species { get; private set; }

        public bool IsOther { get { return Species == null; } }

        public ForestType(string name, double? maxSDI, double minimumShare, HashSet<ISpecies> species)
        {
            Name = name;
            MaxSDI = maxSDI;
            MinimumShare = minimumShare;
            Species = species;
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// The optional ForestTypes table. With it, relative density in prescriptions is SDI divided
    /// by the MaxSDI of the stand's forest type; the stand's current cohorts decide the type, so
    /// it can change over a run. The succession's own relative density is not affected.
    /// </summary>
    public static class ForestTypes
    {
        private static List<ForestType> types;

        public static void Clear() { types = null; }

        public static void Set(List<ForestType> forestTypes) { types = forestTypes; }

        /// <summary>
        /// The forest type of a stand's sites, from species' shares of basal area. Null without a
        /// table, without trees, or if no type fits.
        /// </summary>
        public static ForestType Of(IEnumerable<ActiveSite> sites)
        {
            if (types == null)
                return null;
            Dictionary<ISpecies, double> basalArea = new Dictionary<ISpecies, double>();
            double total = 0;
            foreach (ActiveSite site in sites)
            {
                SiteCohorts siteCohorts = DensityMetrics.SiteCohorts(site);
                if (siteCohorts == null)
                    continue;
                foreach (ISpecies species in siteCohorts.SpeciesWithCohorts)
                    foreach (Cohort cohort in siteCohorts.CohortList(species))
                    {
                        if (cohort.Treenumber <= 0 || !DensityMetrics.CountsTowardDensity(cohort))
                            continue;
                        double ba = DensityMetrics.CohortBasalArea(cohort, cohort.Treenumber);
                        double sum;
                        basalArea.TryGetValue(species, out sum);
                        basalArea[species] = sum + ba;
                        total += ba;
                    }
            }
            if (total <= 0)
                return null;
            foreach (ForestType type in types)
            {
                if (type.IsOther)
                    return type;
                double share = 0;
                foreach (KeyValuePair<ISpecies, double> ba in basalArea)
                    if (type.Species.Contains(ba.Key))
                        share += ba.Value;
                if (share / total > type.MinimumShare)
                    return type;
            }
            return null;
        }

        /// <summary>A stand's metric as prescriptions see it.</summary>
        public static double StandValue(Stand stand, DensityStats stats, DensityMetric metric)
        {
            if (metric == DensityMetric.RelativeDensity)
            {
                ForestType type = Of(stand);
                if (type != null && type.MaxSDI.HasValue)
                    return stats.SDI / type.MaxSDI.Value;
            }
            return stats[metric];
        }
    }
}
