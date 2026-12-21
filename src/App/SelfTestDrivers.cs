namespace MoveIt;

// Self-check for the driver cleanup rules (DriverStale.cs). Pure logic, no Windows calls: it runs on any PC.
public static partial class SelfTest
{
    static string? DriverRulesCheck()
    {
        var text = @"Published Name:     oem1.inf
Original Name:      net.inf
Driver Package Provider: Acme Inc.
Class Name:         Net
Driver Version:     01/02/2020 1.0.0.5

Published Name:     oem2.inf
Original Name:      net.inf
Driver Package Provider: Acme Inc.
Class Name:         Net
Driver Version:     05/06/2022 1.2.0.0

Published Name:     oem3.inf
Original Name:      net.inf
Driver Package Provider: Other Ltd.
Class Name:         Net
Driver Version:     01/01/2018 0.9

Published Name:     oem4.inf
Original Name:      tun.inf
Driver Package Provider: Tunnel Co.
Class Name:         Net
Driver Version:     01/01/2021 2.0.0

Published Name:     oem5.inf
Original Name:      tun.inf
Driver Package Provider: Tunnel Co.
Class Name:         Net
Driver Version:     01/01/2023 3.0.0";
        var raw = DriverStale.ParseEnum(text);
        if (raw.Count != 5) return "the driver list was read as " + raw.Count + " packages, expected 5";
        if (raw[1].Version != "1.2.0.0") return "version not read: " + raw[1].Version;
        // a German Windows: every field NAME is translated, the order and the values are not (Windows 11 24H2 also prints date and version in one field)
        var de = DriverStale.ParseEnum(@"Veröffentlichter Name:  oem9.inf
Originalname:           netwtw10.inf
Treiberpaketanbieter:   Intel Corporation
Klassenname:            Net
Klassen-GUID:           {4d36e972-e325-11ce-bfc1-08002be10318}
Treiberdatum und -version: 03/04/2024 23.5.0.7
Signaturgeber:          Microsoft Windows Hardware Compatibility Publisher");
        if (de.Count != 1 || de[0].Published != "oem9.inf" || de[0].Original != "netwtw10.inf" || de[0].Provider != "Intel Corporation" || de[0].Class != "Net" || de[0].Version != "23.5.0.7")
            return "a driver list in another language was not read";
        if (DriverStale.Compare("10.0.1", "9.0.2") <= 0) return "10.0.1 must be newer than 9.0.2";
        if (DriverStale.Compare("1.0", "1.0.0") != 0) return "1.0 and 1.0.0 must be equal";
        // oem2 is bound to a device, oem1 is the same driver and older -> old. oem3 is another maker (same INF name) -> kept. oem4/oem5 are unbound (a VPN adapter): kept.
        var old = DriverStale.FindSuperseded(raw, new HashSet<string> { "oem2.inf" });
        if (!old.Contains("oem1.inf")) return "the older copy of a driver in use was not found";
        if (old.Contains("oem2.inf")) return "the driver in use was offered for removal";
        if (old.Contains("oem3.inf")) return "a driver of another maker with the same INF name was offered";
        if (old.Contains("oem4.inf") || old.Contains("oem5.inf")) return "an unused (virtual adapter) driver was offered";
        if (DriverStale.FindSuperseded(raw, new HashSet<string>()).Count != 0) return "something was offered although no driver in use is known";
        return null;
    }
}
