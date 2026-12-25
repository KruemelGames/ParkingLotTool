using System;
using System.Collections.Generic;
using System.Linq;
using ParkingLotTool.Geometry.Zellen;
using Unity.Mathematics;

namespace ParkingLotTool.Geometry
{
    /**
     * WELCHES FREIE WEGENDE DARF SICH AN EINE STRASSE HAENGEN? (BUG-38)
     *
     * CS2 haengt jedes freie Ende eines unsichtbaren Fahrwegs an jede
     * Strasse in Reichweite (LocalConnect: halbe Strassenbreite + halbe
     * Wegbreite + 4 m, an Stadtstrassen fuer besitzereigene Wege noch 8 m
     * mehr). Gewollt ist das nur an zwei Stellen: am aeusseren Ende einer
     * Zufahrt und an der eigenen Zoning-Strasse. Jedes andere freie Ende
     * wurde bisher ebenfalls angehaengt - in Parkplaetzen ohne Randstrasse
     * entstanden so Zufahrten, die niemand gesetzt hatte (Bericht BM9K,
     * edi799).
     *
     * Die Wurzel: das Prefab entscheidet am Knoten, ob gesucht wird. Ein
     * Stueck ohne gewolltes Ende bekommt deshalb die verschlossene Variante
     * (Suchmaske 0). Hat ein Stueck ein gewolltes und ein ungewolltes
     * freies Ende, wird es in der Mitte geteilt - jede Haelfte traegt ihr
     * eigenes Prefab. Die Gasse wird dadurch nicht kuerzer.
     *
     * GEWOLLT IST, WAS DIE EIGENE ZONING-STRASSE ERREICHT - nicht nur die
     * exakte `ZoningMuendung`. Ohne Randstrasse enden Gassenstummel 5,04 m
     * neben der Zoning-Achse statt 7,50 m (`--endverschluss`, 2026-11-11);
     * CS2 haengt sie heute ueber LocalConnect an. Die Reichweite ist deshalb
     * die obere Grenze aus GenerateEdgesSystem.FindNodeConnections, mit der
     * Belagbreite statt der schmaleren Kernbreite und den 8 m Zugabe. Grenze
     * dieser Regel: liegt ein solches Ende zugleich nah an einer
     * Stadtstrasse, haengt es sich auch dort an - wie bisher.
     */
    public static class Endverschluss
    {
        /** LocalConnect-Suchweite 4 m + Zugabe 8 m (obere Grenze). */
        private const double Suchweite = 12;

        public readonly struct Teil
        {
            public Teil(float2 a, float2 b, bool offen)
            {
                A = a;
                B = b;
                Offen = offen;
            }

            public float2 A { get; }
            public float2 B { get; }
            /** Darf sich an eine Strasse haengen (Vanilla-Suchmaske). */
            public bool Offen { get; }
        }

        /**
         * Die Kurse eines Innenwegs. Zufahrten bleiben offen, Zoning ist
         * keine Sache dieser Regel. Ist ein Stueck zu kurz zum Teilen,
         * bleibt es offen: eine fehlende Anbindung trennt den Parkplatz,
         * ein Reststueck unter 2 m reicht kaum weiter als heute.
         */
        public static List<Teil> Teile(NetSegment[] netz, NetSegment weg,
            double fahrbreite, double querbreite)
        {
            if (netz == null
                || string.Equals(weg.Kind, "entrance", StringComparison.Ordinal)
                || string.Equals(weg.Kind, "zoning", StringComparison.Ordinal))
                return new List<Teil> { new Teil(weg.A, weg.B, true) };
            var gewolltA = Gewollt(netz, weg, weg.A, fahrbreite, querbreite);
            var gewolltB = Gewollt(netz, weg, weg.B, fahrbreite, querbreite);
            if (!gewolltA && !gewolltB)
                return new List<Teil> { new Teil(weg.A, weg.B, false) };
            var gemischt = gewolltA
                ? Frei(netz, weg.B) && !gewolltB
                : Frei(netz, weg.A);
            if (!gemischt
                || math.distance(weg.A, weg.B) < 2 * ParkingGeometry.NetzMindestlaenge)
                return new List<Teil> { new Teil(weg.A, weg.B, true) };
            var mitte = (weg.A + weg.B) / 2f;
            return gewolltA
                ? new List<Teil> { new Teil(weg.A, mitte, true), new Teil(mitte, weg.B, false) }
                : new List<Teil> { new Teil(weg.A, mitte, false), new Teil(mitte, weg.B, true) };
        }

        /** Ein freies Ende in Reichweite der eigenen Zoning-Strasse. */
        public static bool Gewollt(NetSegment[] netz, NetSegment weg, float2 ende,
            double fahrbreite, double querbreite)
        {
            if (!Frei(netz, ende)) return false;
            var reichweite = (ParkingGeometry.ZoningStrassenbreite
                + ZoningMuendung.EigeneBreite(weg, fahrbreite, querbreite)) / 2 + Suchweite;
            return netz.Any(z => string.Equals(z.Kind, "zoning", StringComparison.Ordinal)
                && Geometrie.AbstandPunktStrecke(new Punkt(ende.x, ende.y),
                    new Punkt(z.A.x, z.A.y), new Punkt(z.B.x, z.B.y)) <= reichweite);
        }

        /** Kein anderer Weg (ausser Zoning) teilt diesen Endpunkt. */
        public static bool Frei(NetSegment[] netz, float2 ende)
            => netz.Count(n => !string.Equals(n.Kind, "zoning", StringComparison.Ordinal)
                && (math.distance(ende, n.A) <= 0.001f || math.distance(ende, n.B) <= 0.001f)) == 1;
    }
}
