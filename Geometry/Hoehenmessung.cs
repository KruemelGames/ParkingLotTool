using System.Collections.Generic;
using Unity.Mathematics;

namespace ParkingLotTool.Geometry
{
    /**
     * WO WIRD DIE GELAENDEHOEHE VOR DEM BAU GEMESSEN? (BUG-46, Issue #34)
     *
     * An jedem Knoten der geplanten Flaechen. Sind Fahr- und Zwischenflaeche
     * beide aus, gibt es keine - und der Bau brach mit "keine Knoten" ab,
     * BEVOR die Lot-Flaeche angelegt war. Beim Bearbeiten waren die alten
     * Wege da schon abgerissen (Log 25.12.2026, 12:22:53). Ein Parkplatz ohne
     * Belag ist aber gewollt (Nutzer 2026-08-24). Dann zaehlt der gezeichnete
     * Umriss: auf ihm liegt die Lot-Flaeche, die immer gebaut wird.
     */
    public static class Hoehenmessung
    {
        public static IEnumerable<float2[]> Ringe(float2[] umriss, params float2[][][] gruppen)
        {
            var gefunden = false;
            foreach (var gruppe in gruppen)
            {
                if (gruppe == null) continue;
                foreach (var ring in gruppe)
                {
                    if (OffeneKnoten(ring) < 3) continue;
                    gefunden = true;
                    yield return ring;
                }
            }
            if (!gefunden && OffeneKnoten(umriss) >= 3) yield return umriss;
        }

        /** Knoten ohne den wiederholten ersten am Ende. */
        public static int OffeneKnoten(float2[] polygon)
        {
            if (polygon == null) return 0;
            var anzahl = polygon.Length;
            if (anzahl > 1 && math.all(polygon[0] == polygon[anzahl - 1])) anzahl--;
            return anzahl;
        }
    }
}
