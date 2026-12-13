using System;
using ShuffleManager.Core.Database;

namespace ShuffleManager.Core.Device
{
    /// <summary>Maps hardware identifiers to the database format the shuffle expects.</summary>
    public static class ShuffleModels
    {
        public const int AppleVendorId = 0x05AC;

        /// <summary>USB product ids of the four shuffle generations.</summary>
        public static int GenerationFromUsbPid(int pid)
        {
            switch (pid)
            {
                case 0x1300: return 1;
                case 0x1301: return 2;
                case 0x1302: return 3;
                case 0x1303: return 4;
                default: return 0;
            }
        }

        public static DbFormat FormatFromGeneration(int gen) =>
            gen == 1 || gen == 2 ? DbFormat.Gen12 : gen == 3 || gen == 4 ? DbFormat.Gen34 : DbFormat.Unknown;

        public static string GenerationName(int gen)
        {
            switch (gen)
            {
                case 1: return "iPod shuffle (1st generation)";
                case 2: return "iPod shuffle (2nd generation)";
                case 3: return "iPod shuffle (3rd generation)";
                case 4: return "iPod shuffle (4th generation)";
                default: return "iPod shuffle";
            }
        }

        public static string FormatName(DbFormat f) =>
            f == DbFormat.Gen12 ? "iPod shuffle (1st/2nd generation)" :
            f == DbFormat.Gen34 ? "iPod shuffle (3rd/4th generation)" : "iPod shuffle";

        /// <summary>
        /// Model numbers as found in SysInfo ("xA564" style; the first letter is a region/revision marker).
        /// Only a hint: many shuffles have no SysInfo at all.
        /// </summary>
        public static DbFormat FormatFromModelNumber(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return DbFormat.Unknown;
            var m = model.Trim().ToUpperInvariant();
            if (m.Length > 4 && !char.IsDigit(m[1])) m = m.Substring(1); // drop leading marker, e.g. "xA564" -> "A564"
            string[] gen1 = { "9724", "9725" };
            string[] gen2 = { "A564", "A947", "A949", "A951", "A953", "B225", "B227", "B228", "B229", "B233", "B518", "B520", "B522", "B524", "B526", "B811", "B813", "B815", "B817", "B681", "B683", "B685", "B779" };
            string[] gen3 = { "B867", "C164", "C306", "C307", "C323", "C381", "C384", "C385" };
            string[] gen4 = { "C584", "C585", "C749", "C750", "C751", "D773", "D774", "D775", "D776", "D777", "D778", "D779", "D780", "E949", "F639", "F640", "F641", "F642", "F643", "F644", "F645", "F646" };
            foreach (var s in gen1) if (m.Contains(s)) return DbFormat.Gen12;
            foreach (var s in gen2) if (m.Contains(s)) return DbFormat.Gen12;
            foreach (var s in gen3) if (m.Contains(s)) return DbFormat.Gen34;
            foreach (var s in gen4) if (m.Contains(s)) return DbFormat.Gen34;
            return DbFormat.Unknown;
        }
    }
}
