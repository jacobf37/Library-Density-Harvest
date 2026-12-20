// Density Harvest library for LANDIS-II: the prescription keywords of density harvests, added
// to the Harvest Management library's parser through its hooks.

using Landis.Core;
using Landis.Library.HarvestManagement;
using Landis.Library.SiteHarvest;
using Landis.Utilities;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Landis.Library.DensityHarvest
{
    /// <summary>
    /// Harvest Management parser with density harvest prescriptions:
    /// <code>
    /// Prescription   ThinFromBelow
    ///     StandRanking        BasalArea         &lt;&lt; or RelativeDensity (Stocking), QMD, SDI, TreesPerHectare, or any Base Harvest ranking
    ///     MinimumBasalArea    30                &lt;&lt; optional: MinimumBasalArea, MinimumRelativeDensity, MinimumQMD, MaximumQMD, MinimumSDI
    ///     SiteSelection       Complete
    ///     ResidualBasalArea   20                &lt;&lt; m2/ha, stand level (default 0)
    ///     RemovalOrder        FromSmallest      &lt;&lt; FromLargest (default) | FromSmallest | Proportional
    ///     SlashFraction       0.5               &lt;&lt; optional, 0-1, default 0 (all slash removed)
    ///     CohortsRemoved      SpeciesList       &lt;&lt; or ClearCut (every cohort eligible)
    ///         PIPO   12.7-60                    &lt;&lt; DBH ranges in cm, or All
    ///         ABCO   All
    ///     Plant               PIPO
    /// </code>
    /// </summary>
    public class DensityParametersParser
        : Landis.Library.HarvestManagement.InputParametersParser
    {
        private readonly ISpeciesDataset speciesDataset;
        private DensityCuttingParameters cutting;
        private DensityCuttingParameters additionalCutting;

        public DensityParametersParser(string extensionName, ISpeciesDataset speciesDataset)
            : base(extensionName, speciesDataset)
        {
            this.speciesDataset = speciesDataset;
        }

        //---------------------------------------------------------------------

        protected override IStandRankingMethod CreateRankingMethod(string name)
        {
            DensityMetric metric;
            if (DensityMetrics.TryParse(name, out metric))
                return new DensityRank(metric);
            return null;
        }

        //---------------------------------------------------------------------

        protected override void ReadAdditionalRankingRequirements(IStandRankingMethod rankingMethod)
        {
            ReadRequirement(rankingMethod, "MinimumBasalArea", DensityMetric.BasalArea, true);
            ReadRequirement(rankingMethod, "MinimumRelativeDensity", DensityMetric.RelativeDensity, true);
            ReadRequirement(rankingMethod, "MinimumQMD", DensityMetric.QMD, true);
            ReadRequirement(rankingMethod, "MaximumQMD", DensityMetric.QMD, false);
            ReadRequirement(rankingMethod, "MinimumSDI", DensityMetric.SDI, true);
        }

        private void ReadRequirement(IStandRankingMethod rankingMethod, string name, DensityMetric metric, bool isMinimum)
        {
            InputVar<double> v = new InputVar<double>(name);
            if (ReadOptionalVar(v))
            {
                if (v.Value.Actual < 0)
                    throw new InputValueException(v.Value.String, "{0} must be 0 or more", name);
                rankingMethod.AddRequirement(new DensityRequirement(metric, v.Value.Actual, isMinimum));
            }
        }

        //---------------------------------------------------------------------

        protected override void ReadCuttingParameters(bool forSingleRepeat)
        {
            DensityCuttingParameters p = new DensityCuttingParameters();

            InputVar<double> residual = new InputVar<double>("ResidualBasalArea");
            if (ReadOptionalVar(residual))
            {
                if (residual.Value.Actual < 0)
                    throw new InputValueException(residual.Value.String, "ResidualBasalArea must be 0 or more (m2/ha)");
                p.ResidualBasalArea = residual.Value.Actual;
            }

            InputVar<string> order = new InputVar<string>("RemovalOrder");
            if (ReadOptionalVar(order))
            {
                RemovalOrder o;
                if (!Enum.TryParse(order.Value.Actual, false, out o))
                    throw new InputValueException(order.Value.String,
                                                  order.Value.String + " is not a removal order",
                                                  new MultiLineText("Valid values: FromLargest, FromSmallest, Proportional"));
                p.Order = o;
            }

            InputVar<double> slash = new InputVar<double>("SlashFraction");
            if (ReadOptionalVar(slash))
            {
                if (slash.Value.Actual < 0 || slash.Value.Actual > 1)
                    throw new InputValueException(slash.Value.String, "SlashFraction must be between 0 and 1");
                p.SlashFraction = slash.Value.Actual;
            }

            if (forSingleRepeat)
                additionalCutting = p;
            else
                cutting = p;
        }

        //---------------------------------------------------------------------

        protected override ICohortSelector ReadCohortSelector(bool forSingleRepeat)
        {
            InputVar<string> cohortSelection = new InputVar<string>("CohortsRemoved");
            ReadVar(cohortSelection);

            if (cohortSelection.Value.Actual == "ClearCut")
                return new DbhCohortSelector(true);

            if (cohortSelection.Value.Actual != "SpeciesList")
                throw new InputValueException(cohortSelection.Value.String,
                                              cohortSelection.Value.String + " is not a valid cohort selection",
                                              new MultiLineText("Valid values: ClearCut or SpeciesList"));

            List<string> namesThatFollow = new List<string> { "Plant", "Prescription", "HarvestImplementations" };
            if (!forSingleRepeat)
            {
                namesThatFollow.Add("SingleRepeat");
                namesThatFollow.Add("MultipleRepeat");
            }

            DbhCohortSelector selector = new DbhCohortSelector(false);
            Dictionary<string, int> speciesLines = new Dictionary<string, int>();
            while (!AtEndOfInput && !namesThatFollow.Contains(CurrentName))
            {
                StringReader line = new StringReader(CurrentLine);
                TextReader.SkipWhitespace(line);
                string name = TextReader.ReadWord(line);
                ISpecies species = speciesDataset[name];
                if (species == null)
                    throw NewParseException("\"{0}\" is not a species name", name);
                int previous;
                if (speciesLines.TryGetValue(name, out previous))
                    throw NewParseException("{0} was already listed on line {1}", name, previous);
                speciesLines[name] = LineNumber;

                int count = 0;
                while (true)
                {
                    TextReader.SkipWhitespace(line);
                    string word = TextReader.ReadWord(line);
                    if (word == "")
                        break;
                    selector.Add(species, ParseDbhRange(word));
                    count++;
                }
                if (count == 0)
                    throw NewParseException("No DBH range (cm) or All after {0}", name);
                GetNextLine();
            }
            if (speciesLines.Count == 0)
                throw NewParseException("Expected at least one species with DBH ranges after CohortsRemoved SpeciesList");
            return selector;
        }

        private DbhRange ParseDbhRange(string word)
        {
            if (word == "All")
                return new DbhRange(0, float.PositiveInfinity);
            int dash = word.IndexOf('-');
            float min, max;
            if (dash > 0
                && float.TryParse(word.Substring(0, dash), NumberStyles.Float, CultureInfo.InvariantCulture, out min)
                && float.TryParse(word.Substring(dash + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out max))
            {
                if (min < 0 || max < min)
                    throw NewParseException("DBH range {0}: need 0 <= minimum <= maximum (cm)", word);
                return new DbhRange(min, max);
            }
            throw NewParseException("\"{0}\" is not a DBH range (min-max, cm) or All", word);
        }

        //---------------------------------------------------------------------

        protected override ICohortCutter CreateCohortCutter(ICohortSelector cohortSelector)
        {
            return new DensityCohortCutter((DbhCohortSelector)cohortSelector,
                                           cutting ?? new DensityCuttingParameters(),
                                           HarvestExtensionMain.ExtType);
        }

        protected override ICohortCutter CreateAdditionalCohortCutter(ICohortSelector cohortSelector)
        {
            return new DensityCohortCutter((DbhCohortSelector)cohortSelector,
                                           additionalCutting ?? new DensityCuttingParameters(),
                                           HarvestExtensionMain.ExtType);
        }
    }
}
