// Density Harvest library for LANDIS-II: stand ranking and requirements by the old forest score.

using Landis.Library.DensityCohorts;
using Landis.Library.HarvestManagement;

namespace Landis.Library.DensityHarvest
{
    /// <summary>
    /// The old forest definition of the harvest file (OldForestFile), or null. The calculation is in
    /// the Density Cohort library, which Density Output uses for its maps too.
    /// </summary>
    public static class OldForestStands
    {
        public static OldForest Definition { get; set; }

        /// <summary>A stand's old forest metrics from its current cohorts, or null without a definition.</summary>
        public static OldForestStand Of(Stand stand)
        {
            return Definition == null ? null : Definition.Evaluate(stand);
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Ranks stands by old forest score, highest first (StandRanking OldForestScore). A score is
    /// 0 to 1; the rank is 1000 times that, because the event log keeps a rank as a whole number.
    /// </summary>
    public class OldForestRank
        : StandRankingMethod
    {
        protected override double ComputeRank(Stand stand, int i)
        {
            //  At least 1: a stand with rank 0 is never harvested, and 0 is still a valid score
            return System.Math.Max(1, 1000 * OldForestStands.Of(stand).Score);
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// A stand is eligible only if it meets (OldForest Meets) or is below (OldForest Below) the old
    /// forest minimums. A stand without an old forest type is neither; OldForest NotMeets takes it
    /// together with the stands below.
    /// </summary>
    public class OldForestClassRequirement
        : IRequirement
    {
        /// <summary>Null for NotMeets.</summary>
        public OldForestClass? Class { get; private set; }

        public OldForestClassRequirement(OldForestClass? oldForestClass)
        {
            Class = oldForestClass;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            OldForestClass current = OldForestStands.Of(stand).Class;
            return Class.HasValue ? current == Class.Value : current != OldForestClass.Meets;
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>Limits on the old forest score (MinimumOldForestScore, MaximumOldForestScore).</summary>
    public class OldForestScoreRequirement
        : IRequirement
    {
        public double Limit { get; private set; }
        public bool IsMinimum { get; private set; }

        public OldForestScoreRequirement(double limit, bool isMinimum)
        {
            Limit = limit;
            IsMinimum = isMinimum;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            double score = OldForestStands.Of(stand).Score;
            return IsMinimum ? score >= Limit : score <= Limit;
        }
    }
}
