// Density Harvest library for LANDIS-II: stand rankings and requirements by density.

using Landis.Library.HarvestManagement;
using System.Collections.Generic;

namespace Landis.Library.DensityHarvest
{
    /// <summary>
    /// Ranks stands by a density metric, highest first (StandRanking BasalArea,
    /// RelativeDensity / Stocking, QMD, SDI or TreesPerHectare).
    /// </summary>
    public class DensityRank
        : StandRankingMethod
    {
        public DensityMetric Metric { get; private set; }

        public DensityRank(DensityMetric metric)
        {
            Metric = metric;
        }

        protected override double ComputeRank(Stand stand, int i)
        {
            return ForestTypes.StandValue(stand, DensityMetrics.Stand(stand), Metric);
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// A stand is eligible only if a density metric is at least (or at most) a value, e.g.
    /// MinimumBasalArea 30.
    /// </summary>
    public class DensityRequirement
        : IRequirement
    {
        public DensityMetric Metric { get; private set; }
        public double Limit { get; private set; }
        public bool IsMinimum { get; private set; }

        public DensityRequirement(DensityMetric metric, double limit, bool isMinimum)
        {
            Metric = metric;
            Limit = limit;
            IsMinimum = isMinimum;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            double value = ForestTypes.StandValue(stand, DensityMetrics.Stand(stand), Metric);
            return IsMinimum ? value >= Limit : value <= Limit;
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// A stand is eligible only if the prescription would cut at least some basal area from it
    /// (MinimumRemovedBasalArea, m2/ha), given its CohortsRemoved list and residuals, were every
    /// site in the stand cut. Without it, a prescription that takes only small trees keeps coming
    /// back to stands that have none left.
    /// </summary>
    public class RemovedBasalAreaRequirement
        : IRequirement
    {
        public double Limit { get; private set; }
        /// <summary>The prescription's cutter, set once its cutting parameters have been read.</summary>
        public DensityCohortCutter Cutter { get; set; }

        public RemovedBasalAreaRequirement(double limit)
        {
            Limit = limit;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            return Cutter.PlannedBasalArea(stand) >= Limit;
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// A stand is eligible if it reaches at least one of several minimums (MinimumRule Any).
    /// </summary>
    public class AnyMinimumRequirement
        : IRequirement
    {
        private readonly List<KeyValuePair<DensityMetric, double>> minimums;

        public AnyMinimumRequirement(List<KeyValuePair<DensityMetric, double>> minimums)
        {
            this.minimums = minimums;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            DensityStats stats = DensityMetrics.Stand(stand);
            foreach (KeyValuePair<DensityMetric, double> minimum in minimums)
                if (ForestTypes.StandValue(stand, stats, minimum.Key) >= minimum.Value)
                    return true;
            return false;
        }
    }
}
