using System;
using System.IO;
using System.Linq;
using ParkingLotTool.Geometry;
using ParkingLotTool.Geometry.Zellen;
using Unity.Mathematics;

internal static partial class Program
{
    /**
     * `--endverschluss` (BUG-38): jedes freie Wegende ist entweder gewollt
     * angebunden (Zufahrt, eigene Zoning-Strasse in Reichweite) oder
     * verschlossen - keines bleibt aus Versehen offen. Kein Stueck wird
     * dabei kuerzer, und jede exakte Zoning-Muendung bleibt offen.
     *
     * Grundlage sind alle gespeicherten Berichtsfaelle, darunter BM9K
     * (edi799): ohne Randstrasse hingen dort zwei Gassenenden an fremden
     * Stadtstrassen. Dazu die Zoning-Faelle aus `--zoningnetz`, mit und
     * ohne Randstrasse.
     */
    private static int RunEndverschluss()
    {
        var fehler = 0;
        void Pruefe(bool ok, string meldung)
        {
            if (ok) return;
            fehler++;
            Console.WriteLine("FEHLER: " + meldung);
        }
        var ordner = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Berichtsfaelle");
        foreach (var pfad in Directory.GetFiles(ordner, "*.json").OrderBy(p => p))
        {
            var settings = BerichtEingabe(pfad, out var site);
            var netz = ParkingGeometry.Build(site, settings).NetLine;
            var name = Path.GetFileName(pfad);
            PruefeEndverschluss(name, netz, settings.Ai, settings.Cw, Pruefe);
            if (!name.StartsWith("BM9K", StringComparison.Ordinal)) continue;
            // edi799: eine Zufahrt, zwei Gassenhaelften mit freiem Ende.
            var gassen = netz.Where(n => n.Kind != "zoning" && n.Kind != "entrance").ToArray();
            Pruefe(gassen.Length == 2, "BM9K: erwartet 2 Gassenstuecke, gefunden " + gassen.Length);
            Pruefe(gassen.All(g => Endverschluss.Teile(netz, g, settings.Ai, settings.Cw).All(t => !t.Offen)),
                "BM9K: ein Gassenende bleibt offen");
        }

        var zsite = new[]
        {
            new float2(-1037.0200f, 118.68977f), new float2(-1180.9188f, 123.62625f),
            new float2(-1184.6006f, 16.356247f), new float2(-1040.7003f, 11.417195f),
        };
        var zmitte = (zsite[0] + zsite[1] + zsite[2] + zsite[3]) / 4f;
        ParkingGeometry.Zoningflaeche Flaeche(int sv, int rv, int sp, int re, double winkel)
        {
            var (laengs, quer) = ParkingGeometry.ZoningRichtungen(winkel);
            var kachel = (float)ParkingGeometry.Zoningparzelle;
            return new ParkingGeometry.Zoningflaeche
            {
                Ecke = zmitte + laengs * (sv * kachel) + quer * (rv * kachel),
                Spalten = sp, Reihen = re, Winkel = winkel,
            };
        }
        int muendungen = 0, stummel = 0;
        foreach (var fall in Zoningnetzfaelle(Flaeche, zsite))
        foreach (var rand in new[] { true, false })
        {
            var s = LayoutSettings.Cs2;
            s.Zellen = true; s.AngleMode = "edge"; s.Auto = false; s.AutomaticEntrances = false;
            s.Entrances = new[] { new Entrance { Edge = 0, Along = 20 } };
            s.Randstrassen = rand;
            s.Zoningflaechen = fall.Flaechen;
            s.Randzoning = fall.Rand;
            var bau = ParkingGeometry.Build(zsite, s);
            var (m, st) = PruefeEndverschluss($"Zoning {fall.Name} Rand={rand}", bau.NetLine, s.Ai, s.Cw, Pruefe);
            muendungen += m;
            stummel += st;
        }
        // Ohne diese Faelle waere die Zoning-Seite der Regel ungeprueft.
        Pruefe(muendungen > 0, "Zoning-Faelle ohne exakte Muendung");
        Pruefe(stummel > 0, "Zoning-Faelle ohne Stummel neben der Zoning-Strasse");
        Console.WriteLine($"Exakte Muendungen {muendungen}, sonstige Enden in Reichweite {stummel} - alle offen.");
        fehler += EndverschlussKonstruiert();
        Console.WriteLine(fehler == 0 ? "Endverschluss: alles gut" : $"Endverschluss: {fehler} Fehler");
        return fehler == 0 ? 0 : 1;
    }

    /**
     * Prueft jedes Stueck eines Netzes. Rueckgabe: exakte Muendungen und
     * gewollte Enden, die keine exakte Muendung sind.
     */
    private static (int Muendungen, int Stummel) PruefeEndverschluss(string fall, NetSegment[] netz,
        double ai, double cw, Action<bool, string> Pruefe)
    {
        bool Nah(float2 a, float2 b) => math.distance(a, b) <= 0.001f;
        int offen = 0, zu = 0, geteilt = 0, muendungen = 0, stummel = 0;
        foreach (var weg in netz)
        {
            if (weg.Kind == "zoning") continue;
            var teile = Endverschluss.Teile(netz, weg, ai, cw);
            var name = $"{fall} {weg.Kind} ({weg.A.x:F2}/{weg.A.y:F2})";
            // Nichts wird kuerzer: die Teile decken das Stueck lueckenlos ab.
            Pruefe(Nah(teile[0].A, weg.A) && Nah(teile[^1].B, weg.B), name + ": Enden verschoben");
            for (var i = 1; i < teile.Count; i++)
                Pruefe(Nah(teile[i - 1].B, teile[i].A), name + ": Luecke zwischen den Teilen");
            var summe = teile.Sum(t => math.distance(t.A, t.B));
            Pruefe(Math.Abs(summe - math.distance(weg.A, weg.B)) < 0.01, name + ": Laenge veraendert");
            Pruefe(teile.All(t => math.distance(t.A, t.B) >= ParkingGeometry.NetzMindestlaenge - 1e-4),
                name + ": Teil unter der Mindestlaenge");
            if (teile.Count > 1) geteilt++;
            foreach (var t in teile) if (t.Offen) offen++; else zu++;
            if (weg.Kind == "entrance")
            {
                Pruefe(teile.Count == 1 && teile[0].Offen, name + ": Zufahrt nicht offen");
                continue;
            }
            // Jedes freie Ende: offen genau dann, wenn es die eigene Zoning-Strasse erreicht.
            var halb = (ParkingGeometry.ZoningStrassenbreite + ZoningMuendung.EigeneBreite(weg, ai, cw)) / 2;
            foreach (var ende in new[] { weg.A, weg.B })
            {
                if (!Endverschluss.Frei(netz, ende)) continue;
                var gewollt = Endverschluss.Gewollt(netz, weg, ende, ai, cw);
                var exakt = netz.Any(z => z.Kind == "zoning"
                    && ZoningMuendung.Muendet(netz, weg, z, ai, cw, out _)
                    && Math.Abs(Geometrie.AbstandPunktStrecke(new Punkt(ende.x, ende.y),
                        new Punkt(z.A.x, z.A.y), new Punkt(z.B.x, z.B.y)) - halb) <= 0.01);
                if (exakt) muendungen++;
                else if (gewollt) stummel++;
                Pruefe(!exakt || gewollt, $"{name}: exakte Muendung nicht gewollt");
                var teil = teile.First(t => Nah(t.A, ende) || Nah(t.B, ende));
                var kurz = math.distance(weg.A, weg.B) < 2 * ParkingGeometry.NetzMindestlaenge;
                Pruefe(teil.Offen == gewollt || kurz && teil.Offen,
                    $"{name}: freies Ende ({ende.x:F2}/{ende.y:F2}) {(teil.Offen ? "offen" : "verschlossen")}, "
                    + $"gewollt {(gewollt ? "ja" : "nein")}");
            }
        }
        Console.WriteLine($"{fall}: {netz.Count(n => n.Kind != "zoning")} Wege, {offen} offen, {zu} verschlossen, "
            + $"{geteilt} geteilt, {muendungen} Muendung(en), {stummel} sonstige in Reichweite");
        return (muendungen, stummel);
    }

    /**
     * Konstruierte Faelle: eine Gasse, die an einem Ende die Zoning-Strasse
     * erreicht und am anderen frei endet, wird geteilt - erreichende
     * Haelfte offen, freie Haelfte verschlossen. Erreichen beide Enden sie,
     * bleibt die Gasse ganz offen; ist das andere Ende verbunden, auch.
     */
    private static int EndverschlussKonstruiert()
    {
        var fehler = 0;
        void Pruefe(bool ok, string meldung)
        {
            if (ok) return;
            fehler++;
            Console.WriteLine("FEHLER: " + meldung);
        }
        string Bild(System.Collections.Generic.List<Endverschluss.Teil> t)
            => string.Join("|", t.Select(x => x.Offen ? "offen" : "zu"));
        const double ai = 7, cw = 3;
        var halb = (float)((ParkingGeometry.ZoningStrassenbreite + ai) / 2);
        var zoning = new NetSegment("zoning", new float2(0, 0), new float2(100, 0));
        // Gasse senkrecht zur Zoning-Strasse, unteres Ende genau an der Muendung.
        var gasse = new NetSegment("aisle", new float2(50, halb), new float2(50, 60));
        var teile = Endverschluss.Teile(new[] { zoning, gasse }, gasse, ai, cw);
        Pruefe(Bild(teile) == "offen|zu", "Muendung + freies Ende: " + Bild(teile));
        Pruefe(Math.Abs(teile.Sum(t => math.distance(t.A, t.B)) - (60 - halb)) < 0.01, "Muendung: Laenge veraendert");

        // Stummel 5,04 m neben der Achse (Ringlos-Fall): ebenfalls gewollt.
        var stummel = new NetSegment("aisle", new float2(50, 5.04f), new float2(50, 40));
        teile = Endverschluss.Teile(new[] { zoning, stummel }, stummel, ai, cw);
        Pruefe(Bild(teile) == "offen|zu", "Stummel + freies Ende: " + Bild(teile));

        // Beide Enden erreichen eine Zoning-Strasse (zweite oben).
        var oben = new NetSegment("zoning", new float2(0, 60 + halb), new float2(100, 60 + halb));
        teile = Endverschluss.Teile(new[] { zoning, oben, gasse }, gasse, ai, cw);
        Pruefe(Bild(teile) == "offen", "Zwei Anbindungen: " + Bild(teile));

        // Anderes Ende verbunden (Querweg): ganz offen, keine Teilung.
        var quer = new NetSegment("cross", new float2(30, 60), new float2(50, 60));
        teile = Endverschluss.Teile(new[] { zoning, gasse, quer }, gasse, ai, cw);
        Pruefe(Bild(teile) == "offen", "Anbindung + Verbindung: " + Bild(teile));
        // Der Querweg selbst: freies Ende 60 m von der Zoning-Strasse -> zu.
        teile = Endverschluss.Teile(new[] { zoning, gasse, quer }, quer, ai, cw);
        Pruefe(Bild(teile) == "zu", "Querweg ohne Anbindung: " + Bild(teile));

        // Knapp ausser Reichweite (Reichweite 7,5 + 12 = 19,5 m).
        var fern = new NetSegment("aisle", new float2(50, 19.6f), new float2(50, 60));
        teile = Endverschluss.Teile(new[] { zoning, fern }, fern, ai, cw);
        Pruefe(Bild(teile) == "zu", "19,6 m entfernt: " + Bild(teile));

        // Ohne Zoning-Strasse ist jedes freie Ende zu (BUG-38).
        teile = Endverschluss.Teile(new[] { gasse }, gasse, ai, cw);
        Pruefe(Bild(teile) == "zu", "Ohne Zoning: " + Bild(teile));
        Console.WriteLine($"Konstruierte Faelle: {(fehler == 0 ? "gut" : fehler + " Fehler")}");
        return fehler;
    }
}
