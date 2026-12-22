// Density Harvest library for LANDIS-II: which density cohorts may be cut.

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.Library.SiteHarvest;
using System.Collections.Generic;

namespace Landis.Library.DensityHarvest
{
    /// <summary>A DBH range, cm, inclusive.</summary>
    public struct DbhRange
    {
        public float Min;
        public float Max;

        public DbhRange(float min, float max)
        {
            Min = min;
            Max = max;
        }

        public bool Contains(float dbh)
        {
            return Min <= dbh && dbh <= Max;
        }

        public override string ToString()
        {
            return float.IsPositiveInfinity(Max) ? "All" : string.Format("{0}-{1}", Min, Max);
        }
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// The cohorts a density prescription may cut: species listed with DBH ranges (cm), or
    /// every cohort (ClearCut). The cutter decides how many trees of them to take.
    /// </summary>
    /// <remarks>
    /// It is an ICohortSelector only so the Harvest Management library can carry it; Universal
    /// cohort views carry no diameter here, so its Harvest method marks nothing.
    /// </remarks>
    public class DbhCohortSelector
        : ICohortSelector
    {
        private readonly Dictionary<ISpecies, List<DbhRange>> ranges;

        /// <summary>True when every cohort of every species is eligible (ClearCut).</summary>
        public bool AllCohorts { get; private set; }

        /// <summary>DBH ranges for every species not listed (AllSpecies line), or null.</summary>
        public List<DbhRange> OtherSpeciesRanges { get; private set; }

        public DbhCohortSelector(bool allCohorts)
        {
            AllCohorts = allCohorts;
            ranges = new Dictionary<ISpecies, List<DbhRange>>();
        }

        public void Add(ISpecies species, DbhRange range)
        {
            List<DbhRange> list;
            if (!ranges.TryGetValue(species, out list))
            {
                list = new List<DbhRange>();
                ranges[species] = list;
            }
            list.Add(range);
        }

        /// <summary>Adds a DBH range for every species that has no line of its own.</summary>
        public void AddOtherSpecies(DbhRange range)
        {
            if (OtherSpeciesRanges == null)
                OtherSpeciesRanges = new List<DbhRange>();
            OtherSpeciesRanges.Add(range);
        }

        public IEnumerable<ISpecies> Species { get { return ranges.Keys; } }

        public IList<DbhRange> RangesFor(ISpecies species)
        {
            List<DbhRange> list;
            return ranges.TryGetValue(species, out list) ? list : OtherSpeciesRanges;
        }

        public bool Selects(ICohort cohort)
        {
            if (AllCohorts)
                return true;
            IList<DbhRange> list = RangesFor(cohort.Species);
            if (list == null)
                return false;
            float d = cohort.Diameter;
            foreach (DbhRange r in list)
                if (r.Contains(d))
                    return true;
            return false;
        }

        void ICohortSelector.Harvest(Landis.Library.UniversalCohorts.ISpeciesCohorts cohorts,
                                     Landis.Library.UniversalCohorts.ISpeciesCohortBoolArray isHarvested)
        {
        }
    }
}
