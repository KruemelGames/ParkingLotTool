using System;
using System.IO;
using System.Linq;
using ParkingLotTool.Geometry;
using Unity.Mathematics;

internal static partial class Program
{
    /**
     * `--hoehenmessung` (BUG-46, Issue #34): der Bau findet in JEDER Stellung
     * der beiden Flaechenschalter etwas, woran er die Gelaendehoehe misst.
     *
     * Der Fehlerfall ist PLT-1B92C946, im Spiel nachgestellt am 25.12.2026:
     * ohne Randstrasse gibt es keinen Gassenbelag, der den Abbruch verdeckt.
     * Dazu alle gespeicherten Berichtsfaelle, auch mit umgekehrter Randstrasse.
     */
    private static int RunHoehenmessung()
    {
        int fehler = 0, geprueft = 0, amUmriss = 0;
        void Pruefe(bool ok, string meldung)
        {
            if (ok) return;
            fehler++;
            Console.WriteLine("FEHLER: " + meldung);
        }

        float2[][] Messe(string fall, ParkingLayout layout, float2[] site, bool strasse, bool deko)
        {
            // Dieselbe Auswahl wie GeplanteBauflaechen; Vorflaechen gibt es nur im Spiel.
            layout.SurfacesForPlacement(strasse, deko, out var gras, out var asphalt);
            var fahrbahn = strasse ? layout.FahrbahnSurface : Array.Empty<float2[]>();
            var gruppen = new[] { gras, asphalt, null, layout.StrassenbelagSurface, fahrbahn };
            var flaechen = gruppen.Where(g => g != null).SelectMany(g => g)
                .Where(r => Hoehenmessung.OffeneKnoten(r) >= 3).ToArray();
            var ringe = Hoehenmessung.Ringe(site, gruppen).ToArray();
            var name = $"{fall}, Strasse={strasse}, Deko={deko}";
            geprueft++;
            Pruefe(ringe.Length > 0, name + ": nichts zu messen, der Bau braeche ab");
            if (flaechen.Length > 0)
                // Mit Flaechen aendert sich nichts: genau sie, in dieser Reihenfolge.
                Pruefe(ringe.SequenceEqual(flaechen), name + ": Messstellen weichen von den Flaechen ab");
            else
            {
                amUmriss++;
                Pruefe(ringe.Length == 1 && ReferenceEquals(ringe[0], site), name + ": nicht am Umriss gemessen");
            }
            return flaechen;
        }

        void AlleStellungen(string fall, float2[] site, LayoutSettings settings)
        {
            var layout = ParkingGeometry.Build(site, settings);
            foreach (var strasse in new[] { true, false })
            foreach (var deko in new[] { true, false })
                Messe(fall, layout, site, strasse, deko);
        }

        var nutzer = new[]
        {
            new float2(-1195.64599609375f, -309.04901123046875f), new float2(-1225.7626953125f, -291.6844177246094f),
            new float2(-1242.1910400390625f, -320.177001953125f), new float2(-1212.0750732421875f, -337.5420227050781f),
        };
        var s = LayoutSettings.Cs2;
        s.Zellen = true; s.AngleMode = "quer"; s.Auto = false; s.AutomaticEntrances = false;
        s.Randstrassen = false; s.Md = 2.5;
        s.Entrances = new[] { new Entrance { Edge = 2, Along = 17.381813049316406 } };
        var bau = ParkingGeometry.Build(nutzer, s);
        Pruefe(bau.Stalls == 14, "PLT-1B92C946: erwartet 14 Plaetze wie im Spiel, gerechnet " + bau.Stalls);
        Pruefe(Messe("PLT-1B92C946", bau, nutzer, false, false).Length == 0,
            "PLT-1B92C946: der Fehlerfall hat doch Flaechen - er stellt nichts mehr nach");
        AlleStellungen("PLT-1B92C946", nutzer, s);

        var ordner = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Berichtsfaelle");
        foreach (var pfad in Directory.GetFiles(ordner, "*.json").OrderBy(p => p))
        {
            var settings = BerichtEingabe(pfad, out var site);
            var name = Path.GetFileName(pfad);
            AlleStellungen(name + " wie gespeichert", site, settings);
            // Die Gegenvariante gibt es nur, wo sie hineinpasst - sonst baut
            // auch das Spiel sie nicht. Ausgelassene Faelle stehen im Bericht.
            settings.Randstrassen = !settings.Randstrassen;
            try { ParkingGeometry.Build(site, settings); }
            catch (Exception e)
            {
                Console.WriteLine($"  ausgelassen: {name} mit Randstrassen={settings.Randstrassen}: {e.Message}");
                continue;
            }
            AlleStellungen(name + " Randstrassen=" + settings.Randstrassen, site, settings);
        }

        Pruefe(!Hoehenmessung.Ringe(new[] { nutzer[0], nutzer[1], nutzer[0] }, null, null).Any(),
            "Umriss aus zwei Ecken gilt als messbar");
        Console.WriteLine($"{geprueft} Stellungen geprueft, davon {amUmriss} am Umriss gemessen.");
        Console.WriteLine(fehler == 0 ? "Hoehenmessung: alles gut" : $"Hoehenmessung: {fehler} Fehler");
        return fehler == 0 ? 0 : 1;
    }
}
