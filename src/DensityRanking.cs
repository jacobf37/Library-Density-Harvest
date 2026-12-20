// Density Harvest library for LANDIS-II: stand rankings and requirements by density.

using Landis.Library.HarvestManagement;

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
            return DensityMetrics.Stand(stand)[Metric];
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
            double value = DensityMetrics.Stand(stand)[Metric];
            return IsMinimum ? value >= Limit : value <= Limit;
        }
    }
}
