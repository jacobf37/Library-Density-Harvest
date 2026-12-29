// Density Harvest library for LANDIS-II: a log of stand density before and after each harvest.

using Landis.Core;
using Landis.Library.DensityCohorts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Landis.Library.DensityHarvest
{
    /// <summary>One stand harvested by a density prescription.</summary>
    public class StandHarvestRecord
    {
        public int Time;
        public string Prescription;
        public int Stand;
        public double Hectares;
        public RemovalOrder Order;
        public double? ResidualTarget;     // m2/ha, null if the prescription has no basal area residual
        public double? ResidualSDI;        // trees/ha at 25.4 cm, or null
        public double? ResidualRD;         // share of MaxSDI, or null
        public string ForestType;          // before cutting; empty without a ForestTypes table
        public double? ForestTypeMaxSDI;   // null if the type uses the species MaxSDI values
        public double SlashFraction;
        public DensityStats Before;
        public DensityStats After;
        public DensityStats Before1in;   // trees >= 2.54 cm DBH (stocking charts)
        public DensityStats After1in;
        public double? TargetRemoval;      // m2/ha, null if no basal area residual
        public double Removed;             // m2/ha
        public int TreesRemoved;           // trees, whole stand
        public double SlashAdded;          // g/m2 summed over cut cells
        public OldForestStand OldForestBefore;   // null without an OldForestFile
        public OldForestStand OldForestAfter;
        public Dictionary<string, double> RemovedBySpecies;  // m2/ha
    }

    //-------------------------------------------------------------------------

    /// <summary>
    /// Writes a CSV row per harvested stand: density before and after (BA m2/ha, trees/ha,
    /// QMD cm, SDI, relative density), basal area targeted and removed, trees removed, slash.
    /// </summary>
    public static class StandLog
    {
        private static StreamWriter writer;

        public static void Open(string path)
        {
            Close();
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            writer = new StreamWriter(path, false);
            writer.WriteLine("Time,Prescription,Stand,Hectares,RemovalOrder,ResidualBA,SlashFraction," +
                             "BA_before,TPH_before,QMD_before,SDI_before,RD_before," +
                             "BA_after,TPH_after,QMD_after,SDI_after,RD_after," +
                             "BA_target_removal,BA_removed,Trees_removed,Slash_gm2," +
                             "BA1_before,TPH1_before,QMD1_before,BA1_after,TPH1_after,QMD1_after,BA_removed_by_species,ResidualSDI,ResidualRD,ForestType,ForestTypeMaxSDI,RDtype_before,RDtype_after," +
                             "OldForestType,OldForest_before,OldForest_after,OldForestScore_before,OldForestScore_after");
        }

        public static void Record(StandHarvestRecord r)
        {
            if (writer == null)
                return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            string bySpecies = string.Join(";", r.RemovedBySpecies.Select(kv => string.Format(ci, "{0}:{1:0.###}", kv.Key, kv.Value)));
            writer.WriteLine(string.Format(ci,
                "{0},{1},{2},{3:0.###},{4},{5:0.###},{6:0.###}," +
                "{7:0.###},{8:0.#},{9:0.##},{10:0.#},{11:0.####}," +
                "{12:0.###},{13:0.#},{14:0.##},{15:0.#},{16:0.####}," +
                "{17:0.###},{18:0.###},{19},{20:0.#}," +
                "{22:0.###},{23:0.#},{24:0.##},{25:0.###},{26:0.#},{27:0.##},{21},{28:0.###},{29:0.####},{30},{31:0.#},{32:0.####},{33:0.####},{34},{35},{36},{37:0.####},{38:0.####}",
                r.Time, r.Prescription, r.Stand, r.Hectares, r.Order, r.ResidualTarget, r.SlashFraction,
                r.Before.BasalArea, r.Before.TreesPerHectare, r.Before.QMD, r.Before.SDI, r.Before.RelativeDensity,
                r.After.BasalArea, r.After.TreesPerHectare, r.After.QMD, r.After.SDI, r.After.RelativeDensity,
                r.TargetRemoval, r.Removed, r.TreesRemoved, r.SlashAdded, bySpecies,
                r.Before1in.BasalArea, r.Before1in.TreesPerHectare, r.Before1in.QMD,
                r.After1in.BasalArea, r.After1in.TreesPerHectare, r.After1in.QMD,
                r.ResidualSDI, r.ResidualRD, r.ForestType, r.ForestTypeMaxSDI,
                r.Before.SDI / r.ForestTypeMaxSDI, r.After.SDI / r.ForestTypeMaxSDI,
                r.OldForestBefore != null ? r.OldForestBefore.TypeName : "",
                r.OldForestBefore != null ? r.OldForestBefore.Class.ToString() : "",
                r.OldForestAfter != null ? r.OldForestAfter.Class.ToString() : "",
                r.OldForestBefore != null ? r.OldForestBefore.Score : (double?)null,
                r.OldForestAfter != null ? r.OldForestAfter.Score : (double?)null));
            writer.Flush();
        }

        public static void Close()
        {
            if (writer != null)
            {
                writer.Close();
                writer = null;
            }
        }
    }

    //-------------------------------------------------------------------------

    internal static class Model
    {
        internal static ICore Core { get; set; }
    }

    /// <summary>Library entry point.</summary>
    public static class Main
    {
        public static void InitializeLib(ICore modelCore)
        {
            Model.Core = modelCore;
        }

        /// <summary>Call once site variables are registered (extension Initialize).</summary>
        public static void InitializeSiteVars(ICore modelCore)
        {
            Model.Core = modelCore;
            DensityMetrics.Initialize(modelCore);
        }
    }
}
