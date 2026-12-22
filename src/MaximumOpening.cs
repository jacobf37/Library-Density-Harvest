// Density Harvest library for LANDIS-II: a limit on the size of the openings a prescription makes.

using Landis.Library.HarvestManagement;
using Landis.SpatialModeling;
using System.Collections.Generic;

namespace Landis.Library.DensityHarvest
{
    /// <summary>
    /// A stand is skipped if cutting it would make an opening larger than a maximum. The
    /// opening is the stand plus every cell this prescription cut less than OpeningYears ago
    /// that connects to it through cell edges (corners do not connect), in any management area.
    /// </summary>
    public class MaximumOpening
        : IHarvestTimeRequirement
    {
        private static readonly RelativeLocation[] edges = new RelativeLocation[] {
            new RelativeLocation(-1, 0), new RelativeLocation(1, 0),
            new RelativeLocation(0, -1), new RelativeLocation(0, 1) };

        /// <summary>Largest opening, ha.</summary>
        public double Hectares { get; private set; }
        /// <summary>A cut cell counts as open while it was cut less than this many years ago.</summary>
        public int Years { get; private set; }

        private ISiteVar<int> yearCut;   // year this prescription last cut the site, 0 = never

        public MaximumOpening(double hectares, int years)
        {
            Hectares = hectares;
            Years = years;
        }

        private bool IsOpen(Site site)
        {
            int year = yearCut[site];
            return year > 0 && Model.Core.CurrentTime - year < Years;
        }

        bool IRequirement.MetBy(Stand stand)
        {
            return MetAtHarvest(stand);
        }

        public bool MetAtHarvest(Stand stand)
        {
            double cellHectares = Model.Core.CellArea;
            int maxCells = (int)((Hectares + 1e-6) / cellHectares);
            HashSet<Location> opening = new HashSet<Location>();
            Queue<Location> toVisit = new Queue<Location>();
            foreach (ActiveSite site in stand)
            {
                opening.Add(site.Location);
                toVisit.Enqueue(site.Location);
            }
            if (opening.Count > maxCells)
                return false;
            if (yearCut == null)
                return true;
            while (toVisit.Count > 0)
            {
                Site site = Model.Core.Landscape.GetSite(toVisit.Dequeue());
                foreach (RelativeLocation edge in edges)
                {
                    Site neighbor = site.GetNeighbor(edge);
                    if (neighbor == null || !neighbor.IsActive || !IsOpen(neighbor) || !opening.Add(neighbor.Location))
                        continue;
                    if (opening.Count > maxCells)
                        return false;
                    toVisit.Enqueue(neighbor.Location);
                }
            }
            return true;
        }

        public void SiteHarvested(ActiveSite site)
        {
            if (yearCut == null)
                yearCut = Model.Core.Landscape.NewSiteVar<int>();
            yearCut[site] = Model.Core.CurrentTime;
        }
    }
}
