// Density Harvest library for LANDIS-II: the prescription keywords of density harvests, added
// to the Harvest Management library's parser through its hooks.

using Landis.Core;
using Landis.Library.DensityCohorts;
using Landis.Library.HarvestManagement;
using Landis.Library.SiteHarvest;
using Landis.Library.Succession;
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
    ///                                           &lt;&lt; or OldForestScore (needs an OldForestFile line)
    ///     MinimumBasalArea    30                &lt;&lt; optional: MinimumBasalArea, MinimumRelativeDensity, MinimumQMD, MaximumQMD, MinimumSDI
    ///     MinimumRule         Any               &lt;&lt; optional: Any (one minimum is enough) or All (default)
    ///     MinimumRemovedBasalArea 2             &lt;&lt; optional: m2/ha the prescription would have to cut, always required (not part of MinimumRule)
    ///     OldForest           Below             &lt;&lt; optional: Meets, Below or NotMeets, the old forest minimums (needs OldForestFile)
    ///     MinimumOldForestScore 0.5             &lt;&lt; optional: 0-1 (needs OldForestFile)
    ///     MaximumOldForestScore 0.8             &lt;&lt; optional: 0-1 (needs OldForestFile)
    ///     MaximumOpening      8.1               &lt;&lt; optional: hectares; skip a stand that would make a larger opening
    ///     OpeningYears        10                &lt;&lt; required with MaximumOpening: cuts younger than this count as open
    ///     SiteSelection       Complete
    ///     ResidualBasalArea   20                &lt;&lt; m2/ha, stand level (default 0 if no residual is given)
    ///     ResidualRelativeDensity 0.25          &lt;&lt; optional: share of MaxSDI
    ///     ResidualSDI         544               &lt;&lt; optional: trees/ha at 25.4 cm; with several residuals, every one is met
    ///     RemovalOrder        FromSmallest      &lt;&lt; FromLargest (default) | FromSmallest | Proportional
    ///     CutLast             PinuPond PinuJeff &lt;&lt; optional: species cut only if the others do not meet the residual
    ///     SlashFraction       0.5               &lt;&lt; optional, 0-1, default 0 (all slash removed)
    ///     CohortsRemoved      SpeciesList       &lt;&lt; or ClearCut (every cohort eligible)
    ///         PIPO   12.7-60                    &lt;&lt; DBH ranges in cm, or All
    ///         ABCO   All
    ///         AllSpecies 0-30                   &lt;&lt; optional: any species without its own line
    ///     Plant               PIPO(300)        &lt;&lt; optional: species, each with trees per site in parentheses (or none)
    ///     Herbicide           ABCO CADE27      &lt;&lt; optional: seedlings to kill; these species cannot establish in the timestep of the harvest
    /// </code>
    /// </summary>
    public class DensityParametersParser
        : Landis.Library.HarvestManagement.InputParametersParser
    {
        private readonly ISpeciesDataset speciesDataset;
        private DensityCuttingParameters cutting;
        private DensityCuttingParameters additionalCutting;
        private RemovedBasalAreaRequirement removedRequirement;   // of the prescription being read, or null
        private DensityCuttingParameters latestCutting;     // of the two above, the one read last

        public DensityParametersParser(string extensionName, ISpeciesDataset speciesDataset)
            : base(extensionName, speciesDataset)
        {
            this.speciesDataset = speciesDataset;
        }

        //---------------------------------------------------------------------

        /// <summary>
        /// Reads the optional OldForestFile line (an "Old Forest" file, see the Density Cohort
        /// library's OldForestInputFile), then the optional ForestTypes table, which gives MaxSDI by forest type for the relative
        /// densities in prescriptions (rankings, minimums and residuals). Nothing else in the model
        /// uses it.
        /// <code>
        /// ForestTypes
        /// >> Type               MaxSDI    Share of basal area and species, or Other
        ///    PineMixedConifer   902       50%   PinuPond PinuJeff PinuLamb
        ///    RedFir             Species   50%   AbieMagn         &lt;&lt; keep the species MaxSDI values
        ///    XericMixedConifer  1112      Other
        /// </code>
        /// A stand gets the first type whose species have more than that share of its basal area,
        /// else the Other type (last line, optional), else the species values.
        /// </summary>
        protected override void ReadParametersBeforePrescriptions()
        {
            OldForestStands.Definition = null;
            InputVar<string> oldForestFile = new InputVar<string>("OldForestFile");
            if (ReadOptionalVar(oldForestFile))
                OldForestStands.Definition = OldForestInputFile.Read(oldForestFile.Value.Actual, Model.Core);

            ForestTypes.Clear();
            if (AtEndOfInput || CurrentName != "ForestTypes")
                return;
            ReadName("ForestTypes");
            List<ForestType> types = new List<ForestType>();
            while (!AtEndOfInput && CurrentName != "Prescription")
            {
                string[] words = CurrentLine.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (types.Count > 0 && types[types.Count - 1].IsOther)
                    throw NewParseException("The Other forest type must be the last one");
                if (words.Length < 3)
                    throw NewParseException("Expected a forest type name, MaxSDI (or Species), and a share with species names (or Other)");
                foreach (ForestType t in types)
                    if (t.Name == words[0])
                        throw NewParseException("Forest type {0} is listed twice", words[0]);

                double? maxSDI = null;
                double number;
                if (words[1] != "Species")
                {
                    if (!double.TryParse(words[1], NumberStyles.Float, CultureInfo.InvariantCulture, out number) || !(number > 0))
                        throw NewParseException("\"{0}\" is not a MaxSDI greater than 0 or the word Species", words[1]);
                    maxSDI = number;
                }

                if (words[2] == "Other")
                {
                    if (words.Length > 3)
                        throw NewParseException("No species names after Other");
                    types.Add(new ForestType(words[0], maxSDI, 0, null));
                }
                else
                {
                    if (!words[2].EndsWith("%")
                        || !double.TryParse(words[2].TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                        || !(number >= 0 && number < 100))
                        throw NewParseException("\"{0}\" is not a share of basal area (0% to below 100%) or the word Other", words[2]);
                    HashSet<ISpecies> list = new HashSet<ISpecies>();
                    for (int i = 3; i < words.Length; i++)
                    {
                        ISpecies species = speciesDataset[words[i]];
                        if (species == null)
                            throw NewParseException("\"{0}\" is not a species name", words[i]);
                        if (!list.Add(species))
                            throw NewParseException("{0} appears more than once", words[i]);
                    }
                    if (list.Count == 0)
                        throw NewParseException("No species names for forest type {0}", words[0]);
                    types.Add(new ForestType(words[0], maxSDI, number / 100, list));
                }
                GetNextLine();
            }
            if (types.Count == 0)
                throw NewParseException("Expected at least one forest type after ForestTypes");
            ForestTypes.Set(types);
        }

        //---------------------------------------------------------------------

        protected override IStandRankingMethod CreateRankingMethod(string name)
        {
            DensityMetric metric;
            if (DensityMetrics.TryParse(name, out metric))
                return new DensityRank(metric);
            if (name == "OldForestScore")
            {
                CheckOldForestFile(name);
                return new OldForestRank();
            }
            return null;
        }

        private void CheckOldForestFile(string name)
        {
            if (OldForestStands.Definition == null)
                throw new InputValueException(name, "{0} needs an OldForestFile line before the prescriptions", name);
        }

        //---------------------------------------------------------------------

        protected override void ReadAdditionalRankingRequirements(IStandRankingMethod rankingMethod)
        {
            List<KeyValuePair<DensityMetric, double>> minimums = new List<KeyValuePair<DensityMetric, double>>();
            ReadMinimum(minimums, "MinimumBasalArea", DensityMetric.BasalArea);
            ReadMinimum(minimums, "MinimumRelativeDensity", DensityMetric.RelativeDensity);
            ReadMinimum(minimums, "MinimumQMD", DensityMetric.QMD);
            double? maximumQMD = ReadNonNegative("MaximumQMD");
            ReadMinimum(minimums, "MinimumSDI", DensityMetric.SDI);

            bool any = false;
            InputVar<string> rule = new InputVar<string>("MinimumRule");
            if (ReadOptionalVar(rule))
            {
                if (rule.Value.Actual != "Any" && rule.Value.Actual != "All")
                    throw new InputValueException(rule.Value.String,
                                                  rule.Value.String + " is not a minimum rule",
                                                  new MultiLineText("Valid values: Any, All"));
                if (minimums.Count < 2)
                    throw new InputValueException(rule.Value.String, "MinimumRule needs at least two density minimums above it");
                any = rule.Value.Actual == "Any";
            }
            if (any)
                rankingMethod.AddRequirement(new AnyMinimumRequirement(minimums));
            else
                foreach (KeyValuePair<DensityMetric, double> minimum in minimums)
                    rankingMethod.AddRequirement(new DensityRequirement(minimum.Key, minimum.Value, true));
            if (maximumQMD.HasValue)
                rankingMethod.AddRequirement(new DensityRequirement(DensityMetric.QMD, maximumQMD.Value, false));

            double? minimumRemoved = ReadNonNegative("MinimumRemovedBasalArea");
            removedRequirement = minimumRemoved.HasValue ? new RemovedBasalAreaRequirement(minimumRemoved.Value) : null;
            if (removedRequirement != null)
                rankingMethod.AddRequirement(removedRequirement);

            ReadOldForestRequirements(rankingMethod);

            InputVar<double> opening = new InputVar<double>("MaximumOpening");
            if (ReadOptionalVar(opening))
            {
                if (opening.Value.Actual < Model.Core.CellArea)
                    throw new InputValueException(opening.Value.String,
                                                  "MaximumOpening ({0} ha) is smaller than one cell ({1} ha), so nothing could be cut",
                                                  opening.Value.String, Model.Core.CellArea);
                InputVar<int> years = new InputVar<int>("OpeningYears");
                ReadVar(years);
                if (years.Value.Actual < 1)
                    throw new InputValueException(years.Value.String, "OpeningYears must be 1 or more");
                rankingMethod.AddRequirement(new MaximumOpening(opening.Value.Actual, years.Value.Actual));
            }
        }

        private void ReadOldForestRequirements(IStandRankingMethod rankingMethod)
        {
            InputVar<string> oldForest = new InputVar<string>("OldForest");
            if (ReadOptionalVar(oldForest))
            {
                CheckOldForestFile(oldForest.Name);
                if (oldForest.Value.Actual != "Meets" && oldForest.Value.Actual != "Below" && oldForest.Value.Actual != "NotMeets")
                    throw new InputValueException(oldForest.Value.String, oldForest.Value.String + " is not an old forest class",
                                                  new MultiLineText("Valid values: Meets, Below, NotMeets"));
                rankingMethod.AddRequirement(new OldForestClassRequirement(
                    oldForest.Value.Actual == "Meets" ? OldForestClass.Meets : oldForest.Value.Actual == "Below" ? OldForestClass.Below : (OldForestClass?)null));
            }
            foreach (string name in new string[] { "MinimumOldForestScore", "MaximumOldForestScore" })
            {
                double? limit = ReadNonNegative(name);
                if (!limit.HasValue)
                    continue;
                CheckOldForestFile(name);
                if (limit.Value > 1)
                    throw new InputValueException(name, "{0} must be between 0 and 1", name);
                rankingMethod.AddRequirement(new OldForestScoreRequirement(limit.Value, name == "MinimumOldForestScore"));
            }
        }

        private void ReadMinimum(List<KeyValuePair<DensityMetric, double>> minimums, string name, DensityMetric metric)
        {
            double? value = ReadNonNegative(name);
            if (value.HasValue)
                minimums.Add(new KeyValuePair<DensityMetric, double>(metric, value.Value));
        }

        /// <summary>Reads an optional number, 0 or more; null if the keyword is not there.</summary>
        private double? ReadNonNegative(string name)
        {
            InputVar<double> v = new InputVar<double>(name);
            if (!ReadOptionalVar(v))
                return null;
            if (v.Value.Actual < 0)
                throw new InputValueException(v.Value.String, "{0} must be 0 or more", name);
            return v.Value.Actual;
        }

        //---------------------------------------------------------------------

        protected override void ReadCuttingParameters(bool forSingleRepeat)
        {
            DensityCuttingParameters p = new DensityCuttingParameters();

            p.ResidualBasalArea = ReadNonNegative("ResidualBasalArea");
            p.ResidualRelativeDensity = ReadNonNegative("ResidualRelativeDensity");
            p.ResidualSDI = ReadNonNegative("ResidualSDI");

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

            InputVar<List<ISpecies>> cutLast = new InputVar<List<ISpecies>>("CutLast", ReadSpeciesNames);
            if (ReadOptionalVar(cutLast))
                p.CutLast = new HashSet<ISpecies>(cutLast.Value.Actual);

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
            latestCutting = p;
        }

        //---------------------------------------------------------------------

        private InputValue<List<ISpecies>> ReadSpeciesNames(StringReader currentLine, out int index)
        {
            TextReader.SkipWhitespace(currentLine);
            index = currentLine.Index;
            string text = currentLine.ReadToEnd().Trim();
            if (text.Length == 0)
                throw new InputValueException();  // missing value
            List<ISpecies> list = new List<ISpecies>();
            foreach (string name in text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                ISpecies species = speciesDataset[name];
                if (species == null)
                    throw new InputValueException(name, "{0} is not a species name.", name);
                if (list.Contains(species))
                    throw new InputValueException(name, "The species {0} appears more than once.", name);
                list.Add(species);
            }
            return new InputValue<List<ISpecies>>(list, text);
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

            List<string> namesThatFollow = new List<string> { "Plant", "Herbicide", "Prescription", "HarvestImplementations" };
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
                bool otherSpecies = name == "AllSpecies";
                ISpecies species = otherSpecies ? null : speciesDataset[name];
                if (species == null && !otherSpecies)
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
                    if (otherSpecies)
                        selector.AddOtherSpecies(ParseDbhRange(word));
                    else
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

        /// <summary>
        /// Reads the optional Plant line: species names, each optionally followed by the number
        /// of trees to plant per site in parentheses, e.g. "Plant  PinuPond(300) AbieConc(150)".
        /// The numbers go to Succession through Planting.SpeciesList (species to number). Either
        /// every species has a number or none does; without numbers each planted species gets the
        /// succession extension's default (Density Succession: one tree).
        /// Also reads the optional Herbicide line, before or after Plant (see ReadHerbicide).
        /// </summary>
        protected override Planting.SpeciesList ReadPlanting()
        {
            List<ISpecies> herbicide = ReadHerbicide();
            Dictionary<ISpecies, uint> numbers = ReadPlantingNumbers();
            if (herbicide == null)
                herbicide = ReadHerbicide();

            if (herbicide != null)
            {
                foreach (ISpecies species in herbicide)
                    if (numbers != null && numbers.ContainsKey(species))
                        throw new InputValueException(species.Name,
                                                      "{0} is in both Plant and Herbicide of the same harvest", species.Name);
                latestCutting.Herbicide = herbicide;
            }

            if (numbers == null)
                return null;
            List<ISpecies> planted = new List<ISpecies>(numbers.Keys);
            if (plantingWithoutNumbers)
                return new Planting.SpeciesList(planted, speciesDataset);
            return new Planting.SpeciesList(planted, speciesDataset, numbers);
        }

        /// <summary>
        /// Reads the optional Herbicide line: species names, e.g. "Herbicide  AcerRubr FaguGran".
        /// None of them can establish (by seed, resprouting or serotiny) on the prescription's
        /// sites in the timestep of the harvest, and their seedlings already there are killed (with
        /// seedling cohorts on). Trees are not affected. Null if the line is not there.
        /// </summary>
        private List<ISpecies> ReadHerbicide()
        {
            InputVar<List<ISpecies>> herbicide = new InputVar<List<ISpecies>>("Herbicide", ReadSpeciesNames);
            return ReadOptionalVar(herbicide) ? herbicide.Value.Actual : null;
        }

        private Dictionary<ISpecies, uint> ReadPlantingNumbers()
        {
            InputVar<Dictionary<ISpecies, uint>> plant =
                new InputVar<Dictionary<ISpecies, uint>>(Landis.Library.SiteHarvest.ParameterNames.Plant, ReadPlantingList);
            return ReadOptionalVar(plant) ? plant.Value.Actual : null;
        }

        private bool plantingWithoutNumbers;

        private InputValue<Dictionary<ISpecies, uint>> ReadPlantingList(StringReader currentLine, out int index)
        {
            TextReader.SkipWhitespace(currentLine);
            index = currentLine.Index;
            string text = currentLine.ReadToEnd().Trim();
            if (text.Length == 0)
                throw new InputValueException();  // missing value

            Dictionary<ISpecies, uint> numbers = new Dictionary<ISpecies, uint>();
            int withNumber = 0;
            int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) break;
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '(') i++;
                string name = text.Substring(start, i - start);
                if (name.Length == 0)
                    throw new InputValueException(text, "Expected a species name before \"(\"");
                ISpecies species = speciesDataset[name];
                if (species == null)
                    throw new InputValueException(name, "{0} is not a species name.", name);
                if (numbers.ContainsKey(species))
                    throw new InputValueException(name, "The species {0} appears more than once.", name);

                uint number = 0;
                int j = i;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] == '(')
                {
                    int close = text.IndexOf(')', j);
                    if (close < 0)
                        throw new InputValueException(text.Substring(j), "Missing \")\"");
                    string word = text.Substring(j + 1, close - j - 1).Trim();
                    if (!uint.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number == 0)
                        throw new InputValueException(word, "\"{0}\" is not a whole number of trees greater than 0", word);
                    withNumber++;
                    i = close + 1;
                }
                numbers.Add(species, number);
            }
            if (withNumber > 0 && withNumber < numbers.Count)
                throw new InputValueException(text, "Give a number of trees in parentheses for every species to plant, or for none.");
            plantingWithoutNumbers = (withNumber == 0);
            return new InputValue<Dictionary<ISpecies, uint>>(numbers, text);
        }

        //---------------------------------------------------------------------

        protected override ICohortCutter CreateCohortCutter(ICohortSelector cohortSelector)
        {
            DensityCohortCutter cutter = new DensityCohortCutter((DbhCohortSelector)cohortSelector,
                                                                 cutting ?? new DensityCuttingParameters(),
                                                                 HarvestExtensionMain.ExtType);
            if (removedRequirement != null)
                removedRequirement.Cutter = cutter;
            return cutter;
        }

        protected override ICohortCutter CreateAdditionalCohortCutter(ICohortSelector cohortSelector)
        {
            return new DensityCohortCutter((DbhCohortSelector)cohortSelector,
                                           additionalCutting ?? new DensityCuttingParameters(),
                                           HarvestExtensionMain.ExtType);
        }
    }
}
