using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Prefabs;
using ParkingLotTool.Geometry;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static ParkingLotTool.Tools.ParkingLotTexte;

namespace ParkingLotTool.Tools
{
    /**
     * DIE KACHELN KOMMEN AUS DEN STRASSEN, NICHT AUS DER FLAECHE.
     *
     * Bis zum 2026-09-03 zeichnete die Vorschau ihr Gitter ueber das
     * gezogene Rechteck und den aeusseren Ring - unabhaengig davon, ob dort
     * ueberhaupt eine Strasse Kacheln erzeugt. Sobald der Nutzer eine
     * Strassenseite abschaltete, log das Bild.
     *
     * Seine Bedingung nennt auch gleich die Falle: *"Wichtig ist aber, dass
     * Tiles nicht verschwinden duerfen, wenn eine andere Strasse welche
     * erzeugt, zum Beispiel gegenueberliegende oder an einer inneren
     * Ecke."* Eine Kachel gehoert also nicht EINER Seite, sondern bleibt,
     * solange IRGENDEINE eingeschaltete Seite sie erreicht.
     *
     * Deshalb wird je Zelle gefragt: erreicht mich eine eingeschaltete
     * Strassenseite? Das ist die Vereinigung, und sie kennt keine
     * Reihenfolge - eine gegenueberliegende Strasse haelt dieselbe Kachel am
     * Leben wie die naechste.
     */
    public sealed partial class ParkingLotToolSystem
    {
        /** CS2 laesst Haeuser hoechstens sechs Zellen tief wachsen. */
        private const int ZoningTiefeGrenze = 6;

        /**
         * Die geplanten Zoning-Strassen mit dem Zustand beider Seiten.
         *
         * Vor dem Bauen gibt es nur den Plan; dann gilt die Panelwahl. Steht
         * die Strasse schon, gilt ihr echter Zustand - nach einer
         * Handschaltung sind beide verschieden, und wahr ist die Strasse.
         */
        internal List<(float2 A, float2 B, bool LinksAn, bool RechtsAn)>
            ZoningStrassenMitSeiten()
        {
            /*
             * DER PLAN WIRD HIER GERECHNET, NICHT AUS DEM BAULAUF GELESEN.
             *
             * Zuerst stand hier `_areaPreviewLayout.NetLine`. Das ist das
             * Ergebnis des Hintergrundlaufs, der den ganzen Parkplatz
             * durchrechnet - und damit beim Ziehen IMMER einen Stand zu alt.
             * Die Kacheln blieben also an der alten Stelle stehen, waehrend
             * die Flaeche schon weiter war; beim Aufziehen einer neuen
             * Flaeche gab es ueberhaupt keinen Lauf und deshalb gar keine
             * Kacheln. Beides hat der Nutzer am 2026-09-03 gemeldet.
             *
             * Das Strassennetz allein kostet nichts - es sind vier Achsen je
             * Flaeche, geschnitten und verschmolzen. Also wird es jeden Frame
             * neu geplant, und die Kacheln haengen am Zeiger statt am
             * letzten fertigen Lauf.
             */
            /*
             * KEIN FRUEHAUSSTIEG MEHR, WENN ES KEINE FLAECHE GIBT.
             *
             * Randzoning kommt ohne gezogene Flaeche aus - und wer hier
             * aussteigt, liefert dann gar keine Strasse, also auch keine
             * Kachel und keinen Anhaltspunkt fuer die 1-Kachel-Regel.
             * Dieselbe Falle hatte am 2026-09-04 schon die Seitenwahl.
             */
            var flaechen = ZoningflaechenMitZug();
            var rzAchsen = RandzoningStrassenplan();
            var netz = flaechen.Count == 0
                ? null
                : ParkingGeometry.ZoningStrassenVorschau(
                    flaechen, _closed && _points.Count >= 3 ? _points : null,
                    Randgruentiefe,
                    // Die Zoningflaechen-Vorschau braucht nur die Achsen; die
                    // Innenrichtung ist Sache der Schleife weiter unten.
                    rzAchsen.Select(r => (r.A, r.B)).ToArray());

            var gebaute = GebauteZoningseiten();
            var alsFeld = flaechen.ToArray();
            List<(float2, float2, bool, bool)> ergebnis = null;

            for (var i = 0; netz != null && i < netz.Count; i++)
            {
                var a = netz[i].A;
                var b = netz[i].B;
                var richtung = b - a;
                if (math.lengthsq(richtung) < 1e-6f) continue;

                bool linksAn;
                bool rechtsAn;
                if (!SucheGebauteSeite(gebaute, a, b, out linksAn, out rechtsAn))
                {
                    // Kein gebautes Gegenstueck: es gilt die Panelwahl.
                    var mitte = (a + b) * 0.5f;
                    var innen = NaechsteZoningmitte(alsFeld, mitte);
                    var zurMitte = innen - mitte;
                    var innenIstLinks =
                        richtung.x * zurMitte.y - richtung.y * zurMitte.x > 0f;
                    // JE KANTE, nicht je Parkplatz - dieselbe Regel wie in
                    // `ParkingLotZoningSides`. Nach aussen zont nur, wer an
                    // SEINER Seite ein Band hat; sonst laegen die Kacheln auf
                    // Buchten, fuer die kein Platz freigehalten wurde.
                    var aussenAn = ParkingGeometry.ZoningAussenkachelnBei(
                        _zoningflaechen, mitte) > 0;
                    linksAn = innenIstLinks ? true : aussenAn;
                    rechtsAn = innenIstLinks ? aussenAn : true;
                }

                // ZULETZT die Handschaltungen - sie sind die Abweichung von
                // dem, was Panelwahl oder gebauter Zustand vorgeben, und
                // muessen deshalb obenauf liegen.
                WendeZoningSeitenplanAn(a, b, ref linksAn, ref rechtsAn);

                ergebnis ??= new List<(float2, float2, bool, bool)>();
                ergebnis.Add((a, b, linksAn, rechtsAn));
            }

            /*
             * DIE RZ-STRASSEN GEHOEREN IN DENSELBEN PLAN.
             *
             * Ohne sie fehlte in der Vorschau genau das, woran sich alles
             * andere ausrichtet - der Nutzer: *"Das ist, als willst du X + Y
             * rechnen, aber entfernst Y."* Sie sind auch die Strassen, aus
             * denen die Kacheln des Randzonings entstehen; ohne sie zeigte
             * die Vorschau dort gar keine.
             *
             * IHRE INNENSEITE IST IMMER AUS. Nach innen liegt der Parkplatz,
             * und dort will der Nutzer keine Kacheln.
             */
            foreach (var rz in rzAchsen)
            {
                var richtung = rz.B - rz.A;
                if (math.lengthsq(richtung) < 1e-6f) continue;

                /*
                 * WO INNEN IST, SAGT DER PLAN - NICHT DIE POLYGONMITTE.
                 *
                 * Hier wurde gefragt, ob der Schwerpunkt des Polygons links
                 * oder rechts der Fahrtrichtung liegt. Bei EINER Strasse
                 * entlang einer Kante geht das immer gut. Bei einer TREPPE
                 * nicht: eine Stufe kann so weit innen liegen, dass der
                 * Schwerpunkt auf ihrer anderen Seite steht - dann zont sie
                 * in den Parkplatz hinein. Der Nutzer: *"Nicht alle Tiles
                 * gehen nach aussen, da findet keine ordentliche Pruefung
                 * statt."*
                 *
                 * `Innen` kommt aus dem Abschnitt und steht senkrecht auf der
                 * Gasse, von der bedienten Kante weg. Die Polygonmitte bleibt
                 * als Rueckfall fuer den Weg mit Randstrassen, wo es keine
                 * Abschnitte gibt.
                 */
                /*
                 * DIESELBE EINE REGEL WIE BEIM BAUEN.
                 *
                 * Hier stand dasselbe Geflecht noch einmal: erst der
                 * Abschnittsplan, sonst der Schwerpunkt des Polygons. Die
                 * Vorschau ist damit eine ZWEITE Wahrheit ueber dieselbe
                 * Frage - und als ich am 2026-09-16 die Regel beim Bauen
                 * berichtigte, blieb die Vorschau auf der alten stehen. Der
                 * Nutzer sah weiter dasselbe Bild.
                 *
                 * Gefragt wird deshalb hier wie dort: Randzoning waechst zur
                 * Kante hin, fuer die es gewaehlt wurde. Aussen ist die
                 * Richtung zum naechsten Punkt des Umrisses.
                 */
                var innenrichtung = InnenAusUmriss(
                    (rz.A + rz.B) * 0.5f, richtung, _points,
                    _randzoning.Select(l => (l.A, l.B)).ToArray());
                if (math.lengthsq(innenrichtung) < 1e-6f) continue;
                var innenLinks =
                    richtung.x * innenrichtung.y
                    - richtung.y * innenrichtung.x > 0f;

                /*
                 * KEINE HANDSCHALTUNG AN EINER RZ-STRASSE.
                 *
                 * Hier stand `WendeZoningSeitenplanAn` - damit liess sich die
                 * Innenseite doch noch einschalten, und die Vorschau zeigte
                 * dann Kacheln im Parkplatz. Der Nutzer: *"Wenn ich auf die
                 * Linie vom Polygon klicke, soll es kein Innen oder Aussen
                 * geben, sondern NUR aussen."*
                 *
                 * Es ist keine Wahl, sondern die Bauart: nach innen liegt der
                 * Parkplatz. Eine Einstellmoeglichkeit dafuer waere eine, die
                 * nur falsch benutzt werden kann.
                 */
                ergebnis ??= new List<(float2, float2, bool, bool)>();
                ergebnis.Add((rz.A, rz.B, !innenLinks, innenLinks));
            }
            return ergebnis;
        }

        /**
         * Die Randstrassenstuecke, die durch Randzoning zu Zoning-Strassen
         * geworden sind - live gerechnet wie der uebrige Plan.
         *
         * Die Tiefe kommt aus den Reglern: Randabstand plus Buchttiefe ergibt
         * die aeussere Fahrbahnkante, plus die halbe Fahrgasse die Achse.
         * Dieselbe Rechnung wie im Zellenkern
         * (`Randstrassenmittellinientiefe`); sie hier nachzubauen ist der
         * Preis dafuer, dass die Vorschau nicht auf den Baulauf wartet.
         */
        /**
         * Fuer das Overlay: die Achsen der RZ-Strassen.
         *
         * NICHT die Polygonlinien - die liegen 10,4 m weiter aussen. Wer die
         * Kacheln von dort rastert, setzt sie eine Buchtreihe daneben.
         */
        internal IReadOnlyList<(float2 A, float2 B, float2 Innen)>
            RandzoningStrassenAchsen => RandzoningStrassenplan();

        private IReadOnlyList<(float2 A, float2 B, float2 Innen)>
            RandzoningStrassenplan()
        {
            if (_randzoning.Count == 0 || !_closed || _points.Count < 3)
                return System.Array.Empty<(float2, float2, float2)>();

            /*
             * ZUERST DIE ACHSEN AUS DEM PLAN - GERATEN WIRD NUR NOTFALLS.
             *
             * Hier wurde die Achse jedes Mal neu gerechnet: 10,4 m parallel
             * nach innen, die Stelle der frueher ERZWUNGENEN Strasse. Seit
             * dem 2026-09-10 ist die naechstliegende Fahrgasse die
             * RZ-Strasse, und an einer schraegen Kante ist sie weder
             * parallel noch 10,4 m entfernt. Die Vorschau rasterte die
             * Kacheln also an einer Linie, an der keine Strasse liegt.
             *
             * Der Nutzer im Spiel: *"Nein tut sie nicht [richtig anzeigen].
             * Und auch auffaellig, dass die Tiles nach innen gehen statt
             * aussen."*
             *
             * `RandzoningRoad` steht im fertigen Layout und ist genau das,
             * was gebaut wird. Es kommt aus dem Hintergrundlauf und ist
             * deshalb einen Zug alt - fuer die RZ-Linien ist das harmlos,
             * die setzt der Nutzer mit einem Klick auf eine Kante und nicht
             * ziehend (siehe die Regel zur veralteten Vorschau).
             */
            var achsen = _areaPreviewLayout?.RandzoningRoad;
            if (achsen != null && achsen.Length > 0) return achsen;

            /*
             * NOTFALL: noch kein Layout. Dann die alte Rechnung, damit beim
             * Setzen der ersten Linie ueberhaupt etwas zu sehen ist. Ein
             * Nichts waere schlimmer als eine Naeherung.
             */
            var e = _uiSystem?.CurrentSettings();
            var tiefe = e == null ? 10.4 : e.Es + e.Sl + e.Ai / 2;
            // Ohne Plan auch ohne Richtung: der Nullvektor sagt der Schleife
            // oben, dass sie wie frueher ueber die Polygonmitte entscheidet.
            var genaehert = ParkingGeometry.RandzoningStrassen(
                _randzoning, _points, tiefe);
            if (genaehert == null || genaehert.Count == 0)
                return System.Array.Empty<(float2, float2, float2)>();
            var mitRichtung = new (float2 A, float2 B, float2 Innen)[genaehert.Count];
            for (var i = 0; i < genaehert.Count; i++)
                mitRichtung[i] = (genaehert[i].A, genaehert[i].B, float2.zero);
            return mitRichtung;
        }

        /**
         * Was am Zeiger stehen soll - Kachelzahl oder Seitenbefund.
         *
         * Ansage des Nutzers: *"Im User-Feedback sollte am besten auch
         * stehen X * Y tiles anstatt nur im UI oben."* Wer die Flaeche
         * aufzieht, schaut auf die Flaeche und nicht ins Panel.
         *
         * Die Reihenfolge ist die der Aufmerksamkeit: der Seitenschalter
         * geht vor, dann die Flaeche in der Hand, dann die unter dem Zeiger,
         * zuletzt die gewaehlte.
         */
        internal string ZoningZeigertext
        {
            get
            {
                if (ZoningSeitenModus) return ZoningSeitenBefund;
                if (!ZoningModus) return null;

                var f = ZoningVorschau;
                // Ueber die Kante hinaus gezogen: sagen, wo das Feld stehen bleibt.
                if (f != null && _zoningZugVersuch != null)
                    return T("zoningGeist.zugStopp", ("breite", f.Spalten), ("tiefe", f.Reihen));
                if (f == null && _zoningHover >= 0
                    && _zoningHover < _zoningflaechen.Count)
                    f = _zoningflaechen[_zoningHover];
                // Vor der gewaehlten Flaeche: was am Zeiger entstehen wuerde.
                if (f == null && ZoningGeistSichtbar) return ZoningGeistText();
                if (f == null && ZoningAuswahl >= 0
                    && ZoningAuswahl < _zoningflaechen.Count)
                    f = _zoningflaechen[ZoningAuswahl];
                if (f == null) return null;

                // Die Meter stehen dabei: Kacheln allein sind keine Groesse,
                // die man im Gelaende abschaetzen kann.
                var breite = f.Spalten * ParkingGeometry.Zoningparzelle;
                var tiefe = f.Reihen * ParkingGeometry.Zoningparzelle;
                return TN("zoningKacheln.zeiger", f.Spalten * f.Reihen,
                    ("spalten", f.Spalten), ("reihen", f.Reihen),
                    ("parzellen", TN("zoning.parzellen", f.Parzellen)),
                    ("breite", breite.ToString("F0")), ("tiefe", tiefe.ToString("F0")));
            }
        }

        /**
         * Die gesetzten Flaechen UND die, die gerade aufgezogen wird.
         *
         * Beim Aufziehen liegt die neue Flaeche in `_zoningZug` und noch
         * nicht in der Liste - sie kommt erst beim Loslassen hinein. Ohne
         * sie plante die Vorschau ihre Strassen nicht, und der Nutzer sah
         * beim Erstellen gar keine Kacheln. Beim SCHIEBEN steht die Flaeche
         * dagegen schon in der Liste und wird dort laufend nachgefuehrt.
         */
        private List<ParkingGeometry.Zoningflaeche> ZoningflaechenMitZug()
        {
            var flaechen = new List<ParkingGeometry.Zoningflaeche>(
                _zoningflaechen.Count + 1);
            flaechen.AddRange(_zoningflaechen);
            if (ZoningVorschau != null) flaechen.Add(ZoningVorschau);
            return flaechen;
        }

        /**
         * Liegt diese Zelle auf einer Zoning-Strasse?
         *
         * Befund des Nutzers: *"Tiles werden auf Zoning-Strassen angezeigt,
         * obwohl sie da nicht sein sollten."*
         *
         * Vorher wurde das ueber die ZELLENNUMMER entschieden: der Ring
         * direkt um die eigenen Parzellen galt als Fahrbahn. Das stimmt nur,
         * solange eine Flaeche fuer sich steht. Sobald sich zwei eine
         * Strasse teilen oder eine Strasse an einer fremden Flaeche
         * entlanglaeuft, trifft es die falschen Zellen - und die richtigen
         * nicht.
         *
         * Die Strasse selbst zu fragen, ist unabhaengig davon, wem sie
         * gehoert: was innerhalb der halben Fahrbahnbreite liegt, ist
         * Fahrbahn. Punkt.
         */
        internal static bool ZoningZelleAufStrasse(
            IReadOnlyList<(float2 A, float2 B, bool LinksAn, bool RechtsAn)> strassen,
            float2 mitte)
        {
            if (strassen == null) return false;

            /*
             * NUR DIE STRECKE SELBST, KEIN UEBERSTAND AN DEN ENDEN.
             *
             * Hier stand zuerst eine Verlaengerung um die halbe Breite - mit
             * dem Gedanken, an einer Ecke biege die Strasse ja weiter. Das
             * war falsch, und es hat genau die Kacheln gefressen, die dem
             * Nutzer gefehlt haben:
             *
             *   "Bei Outside und Both werden die Tiles an der Ecke immer
             *   noch nicht richtig angezeigt. Beim Verschieben flackern
             *   manchmal die 2 fehlenden Tiles auf."
             *
             * Die Rechnung dazu: die Eckkachel der aeusseren Reihe liegt
             * 8,0 m hinter dem Ende der Querstrasse. Mit dem Ueberstand von
             * 4 m rueckte deren Fusspunkt auf 4 m heran, und der Abstand
             * fiel auf 3,99 m - eine Handbreit unter der Schwelle von
             * 4,01 m. Deshalb verschwand die Kachel, und deshalb flackerte
             * sie: 3,99 gegen 4,01 entscheidet die letzte Nachkommastelle
             * der Drehung.
             *
             * Die Ecke selbst braucht den Ueberstand gar nicht - dort liegt
             * die ANDERE Strasse, und die wird ohnehin mitgefragt.
             */
            var halb = (float)ParkingGeometry.ZoningStrassenbreite * 0.5f + 0.01f;

            for (var i = 0; i < strassen.Count; i++)
            {
                var s = strassen[i];
                var spanne = s.B - s.A;
                var laenge = math.length(spanne);
                if (laenge < 1e-6f) continue;
                var richtung = spanne / laenge;
                var laengs = math.clamp(
                    math.dot(mitte - s.A, richtung), 0f, laenge);
                if (math.distance(mitte, s.A + richtung * laengs) < halb)
                    return true;
            }
            return false;
        }

        /**
         * Die schon gebauten Kanten dieses Parkplatzes mit ihrem echten
         * Seitenzustand.
         *
         * NUR DIE DES EIGENEN TRAEGERS. Der naheliegende Weg waere eine
         * Abfrage ueber alle Kanten der Welt - der laeuft aber JEDEN FRAME
         * und wuerde in einer grossen Stadt jede Strasse anfassen, um am
         * Ende zwei Dutzend zu behalten. Der Traeger hat die eigenen ohnehin
         * in seinem `SubNet`-Puffer stehen, und mehr braucht die Vorschau
         * nicht: sie zeigt den Parkplatz, an dem gerade gearbeitet wird.
         *
         * Vor dem ersten Bau gibt es nichts - dann faellt die Panelwahl.
         */
        private List<(float2 A, float2 B, bool LinksAn, bool RechtsAn)>
            GebauteZoningseiten()
        {
            /*
             * ZAEHLER AN JEDE ABBRUCHSTELLE.
             *
             * Faellt diese Abfrage aus, gilt fuer JEDE Kante die Panelwahl -
             * und die heisst innen an. Aus einer einzigen geschalteten Seite
             * werden dann vier. Genau das meldet der Nutzer am 2026-09-23:
             * *"Hatte innen nur eine Seite an, dann Zone gemalt fuer Haus und
             * im Edit waren alle 4 an."* Welche der fuenf Abbruchstellen es
             * ist, sagt nur eine Messung; die Methode laeuft in jedem Bild,
             * deshalb wird nur bei AENDERUNG geschrieben.
             */
            string grund = null;
            List<(float2, float2, bool, bool)> ergebnis = null;
            var prefabs = new System.Collections.Generic.HashSet<Entity>();
            var traeger = Entity.Null;
            var subNetLaenge = -1;
            var fremd = 0;

            var lot = AktuellesZoningLot;
            if (lot == Entity.Null || !EntityManager.Exists(lot))
                grund = "kein Lot";
            else if (!EntityManager.HasComponent<ParkingLotCarrierReference>(lot))
                grund = "Lot ohne Traegerreferenz";
            else
            {
                traeger = EntityManager
                    .GetComponentData<ParkingLotCarrierReference>(lot).Carrier;
                if (traeger == Entity.Null || !EntityManager.Exists(traeger))
                    grund = "Traeger fehlt";
                else if (!EntityManager.HasBuffer<Game.Net.SubNet>(traeger))
                    grund = "Traeger ohne SubNet-Puffer";
                else
                {
                    subNetLaenge = EntityManager
                        .GetBuffer<Game.Net.SubNet>(traeger, true).Length;
                    prefabs = SammleZoningPrefabs();
                    if (prefabs.Count == 0) grund = "kein Zoning-Prefab";
                    else if (subNetLaenge == 0) grund = "SubNet-Puffer LEER";
                }
            }
            if (grund != null)
            {
                MeldeZoningseitenAusfall(grund, subNetLaenge, 0, 0);
                return null;
            }

            var subNets = EntityManager.GetBuffer<Game.Net.SubNet>(traeger, true);
            for (var i = 0; i < subNets.Length; i++)
            {
                var kante = subNets[i].m_SubNet;
                if (!EntityManager.Exists(kante)) continue;
                if (!EntityManager.HasComponent<PrefabRef>(kante)) continue;
                if (!prefabs.Contains(
                        EntityManager.GetComponentData<PrefabRef>(kante).m_Prefab))
                {
                    fremd++;
                    continue;
                }
                if (!EntityManager.HasComponent<Curve>(kante)) continue;

                var kurve = EntityManager.GetComponentData<Curve>(kante).m_Bezier;
                ergebnis ??= new List<(float2, float2, bool, bool)>();
                ergebnis.Add((
                    new float2(kurve.a.x, kurve.a.z),
                    new float2(kurve.d.x, kurve.d.z),
                    !LiestSeite(kante, true),
                    !LiestSeite(kante, false)));
            }
            MeldeZoningseitenAusfall(ergebnis == null
                ? "keine Zoningkante im SubNet" : null,
                subNets.Length, ergebnis?.Count ?? 0, fremd);
            return ergebnis;
        }

        /** Meldet nur, wenn sich das Bild seit dem letzten Bild aendert. */
        private string _zoningseitenStand;

        private void MeldeZoningseitenAusfall(string grund, int subNet,
                                              int gefunden, int fremd)
        {
            var stand = grund ?? ("ok " + gefunden);
            stand += "|" + subNet + "|" + fremd;
            if (stand == _zoningseitenStand) return;
            _zoningseitenStand = stand;
            if (grund == "kein Lot")
                // Neuer Entwurf: es gibt noch keine gebaute Kante, die Panelwahl
                // gilt zu Recht. Als Warnung stand das bei jedem Oeffnen im Log.
                Mod.log.Info("PLT-Zoningseiten: kein gebauter Parkplatz in Arbeit - es gilt die Panelwahl.");
            else if (grund == null)
                Mod.log.Info("PLT-Zoningseiten GELESEN: " + gefunden
                    + " gebaute Zoningkante(n) im Traeger (SubNet " + subNet
                    + ", davon " + fremd + " fremde). Die Seiten kommen aus "
                    + "dem gebauten Zustand.");
            else
                Mod.log.Warn("PLT-Zoningseiten NICHT LESBAR: " + grund
                    + " (SubNet " + subNet + ", fremde " + fremd + "). "
                    + "JEDE Kante faellt jetzt auf die Panelwahl zurueck - "
                    + "aus einer geschalteten Seite werden dadurch alle.");
        }

        private static bool SucheGebauteSeite(
            IReadOnlyList<(float2 A, float2 B, bool LinksAn, bool RechtsAn)> gebaute,
            float2 a, float2 b, out bool linksAn, out bool rechtsAn)
        {
            linksAn = true;
            rechtsAn = true;
            if (gebaute == null) return false;
            for (var i = 0; i < gebaute.Count; i++)
            {
                if (!ZoningSelbeKante(gebaute[i].A, gebaute[i].B, a, b)) continue;
                linksAn = gebaute[i].LinksAn;
                rechtsAn = gebaute[i].RechtsAn;
                return true;
            }
            return false;
        }

        /**
         * Erreicht eine eingeschaltete Strassenseite diese Zelle?
         *
         * Drei Bedingungen, und alle drei muessen gelten: die Zelle liegt auf
         * der richtigen SEITE, sie liegt innerhalb der LAENGE des Stuecks,
         * und sie ist hoechstens sechs Zellen TIEF entfernt - weiter laesst
         * CS2 nichts wachsen.
         *
         * Geprueft wird gegen ALLE Stuecke; das erste, das passt, genuegt.
         * Genau darin liegt die Bedingung des Nutzers: eine
         * gegenueberliegende Strasse haelt dieselbe Kachel am Leben.
         */
        /**
         * WIE SICHER IST DIESE KACHEL?
         *
         * `Keine` - da kommt nichts. `Sicher` - genau eine Strasse bedient
         * sie. `Unsicher` - MEHRERE tun es, und dann entscheidet CS2 erst
         * nach dem Bauen, welcher Block sie bekommt.
         *
         * Warum das ueberhaupt eine eigene Antwort braucht, steht im
         * Dekompilat (`Game.Zones/CellOverlapJobs.cs`, Zeilen 245 und 258):
         * ueberlappen sich zwei Bloecke, gewinnt der mit der KLEINEREN
         * `BuildOrder`, also die aeltere Strasse. Beide entstehen bei uns im
         * selben Bauvorgang; welche CS2 als aelter fuehrt, steht vorher nicht
         * fest. Der Nutzer hat genau das gesehen: *"manchmal kommen die
         * doppelt vor oder eine Tile kommt hinzu wenn ich eine ganz andere
         * Linie umschalte."* Das ist kein Anzeigefehler, das ist CS2.
         *
         * Eine Zahl zu behaupten, die hinterher nicht stimmt, waere das
         * Schlechteste. Also sagt die Vorschau, was sie weiss.
         */
        internal enum Kachelstand { Keine, Sicher, Unsicher }

        /**
         * EIN STUECK UNTER 16 m ERZEUGT GAR KEINEN BLOCK.
         *
         * `BlockSystem.CreateBlocks` rechnet
         * `num10 = floor((Laenge + 0,1) / 8)` und steigt bei `num10 < 2`
         * aus - ohne Block, ohne Zellen. Alles unter zwei Zellen bekommt
         * also nichts. Das erklaert die leere Innenecke einer L-Form: das
         * Stueck dort ist zu kurz.
         */
        private const float BlockMindestlaenge = 16f;

        internal static bool ZoningZelleErreicht(
            IReadOnlyList<(float2 A, float2 B, bool LinksAn, bool RechtsAn)> strassen,
            float2 mitte)
            => ZoningZellenstand(strassen, mitte) != Kachelstand.Keine;

        internal static Kachelstand ZoningZellenstand(
            IReadOnlyList<(float2 A, float2 B, bool LinksAn, bool RechtsAn)> strassen,
            float2 mitte,
            IReadOnlyList<ParkingGeometry.Zoningflaeche> flaechen = null)
        {
            if (strassen == null) return Kachelstand.Keine;

            /*
             * DIE TIEFE WIRD AB DER STRASSENMITTE GEMESSEN.
             *
             * Die erste Zellenmitte liegt 8 m von der Fahrbahnmitte
             * entfernt: 4 m halbe Fahrbahn, dann die halbe Zelle. Die
             * sechste liegt bei 8 + 5*8 = 48 m. Genau 48 ist also die
             * Grenze - nicht 52, wie ein aufgeschlagenes halbes
             * Strassenprofil nahelegen wuerde.
             */
            var tiefe = (float)(ZoningTiefeGrenze * ParkingGeometry.Zoningparzelle);

            /*
             * UND AN JEDES ENDE HAENGT CS2 4 m AN.
             *
             * Das ist dieselbe Rechnung, die schon die Kachelzahl erklaert
             * hat: `Kacheln = Laenge/8 + 1`. Ein 48-m-Stueck deckt 56 m ab,
             * also sieben Zellenmitten von 0 bis 48. Die Grenze zaehlt NICHT
             * mit, sonst waere es eine Zelle zu viel - genau der Spalt, den
             * der Nutzer am 2026-09-03 im Bild gezeigt hat.
             */
            var ueberstand =
                (float)ParkingGeometry.ZoningStrassenbreite * 0.5f - 0.01f;

            var bediener = 0;
            for (var i = 0; i < strassen.Count; i++)
            {
                var s = strassen[i];
                var spanne = s.B - s.A;
                var laenge = math.length(spanne);
                if (laenge < 1e-6f) continue;
                // Zu kurz fuer einen eigenen Block - siehe BlockMindestlaenge.
                if (laenge + 0.1f < BlockMindestlaenge) continue;
                var richtung = spanne / laenge;

                var laengs = math.dot(mitte - s.A, richtung);
                if (laengs < -ueberstand || laengs > laenge + ueberstand) continue;

                var lot = s.A + richtung * laengs;
                var abstand = math.distance(mitte, lot);

                /*
                 * NACH AUSSEN GILT DIE EINGESTELLTE BANDTIEFE, NICHT 6.
                 *
                 * CS2 zont ab einer Strasse bis zu sechs Zellen, und genau
                 * so sahen die Kacheln aus, sobald eine Aussenseite anging -
                 * sechs Reihen, egal ob der Nutzer zwei eingestellt hatte.
                 * Er hat es beim Zeigen auf die Linie gemerkt: *"Die
                 * voranzeige beim hovern ueber die Linie sollte auch die
                 * groesse der Outerband visualisieren anstatt direkt auf 6
                 * zu gehen."*
                 *
                 * Gezeigt wird deshalb, was der Parkplatz FREIHAELT. Was
                 * darueber hinaus geht, haelt er nicht frei, und eine Kachel
                 * dort laege auf einer Bucht.
                 */
                var grenze = tiefe;
                if (flaechen != null
                    && ParkingGeometry.ZoningSeiteBei(flaechen, lot,
                        out var fi, out var seite,
                        (float)ParkingGeometry.ZoningStrassenbreite)
                    && ParkingGeometry.ZoningSeiteIstAussen(
                        flaechen[fi], seite, mitte))
                {
                    var kacheln = ParkingGeometry.ZoningAussenkacheln(
                        flaechen[fi], seite);
                    // Dieselbe Rechnung wie oben fuer die Sechs: Zelle n liegt
                    // bei 8*n von der Fahrbahnmitte, also ist n*8 die Grenze.
                    if (kacheln > 0)
                        grenze = math.min(grenze,
                            (float)(kacheln * ParkingGeometry.Zoningparzelle));
                }
                if (abstand > grenze + 0.01f) continue;

                var zurZelle = mitte - lot;
                var links = richtung.x * zurZelle.y - richtung.y * zurZelle.x > 0f;
                if (!(links ? s.LinksAn : s.RechtsAn)) continue;

                // Und der Weg dorthin muss frei sein. Gezaehlt wird ab der
                // Fahrbahnkante, nicht ab der Mitte: an einer Ecke endet die
                // Querstrasse genau auf der Achse, und das ist kein
                // Hindernis, sondern der Anschluss.
                var start = lot + (mitte - lot) / abstand
                    * ((float)ParkingGeometry.ZoningStrassenbreite * 0.5f + 0.1f);
                if (VerdecktEineAndereStrasse(strassen, i, start, mitte)) continue;
                /*
                 * NICHT BEIM ERSTEN TREFFER AUFHOEREN.
                 *
                 * Vorher stand hier `return true`. Damit war die Frage
                 * beantwortet, aber die interessantere blieb offen: bedient
                 * noch eine ZWEITE Strasse dieselbe Kachel? Genau die sind
                 * die strittigen, und genau die springen beim Umschalten
                 * einer anderen Linie hin und her.
                 */
                if (++bediener > 1) return Kachelstand.Unsicher;
            }
            return bediener > 0 ? Kachelstand.Sicher : Kachelstand.Keine;
        }

        /**
         * LIEGT EINE ANDERE STRASSE ZWISCHEN STRASSE UND ZELLE?
         *
         * Das war die Regel, die gefehlt hat - und ohne sie war die Anzeige
         * unbrauchbar. Der Nutzer hat es an der einfachsten Form gemerkt:
         * *"Ziehe ich 3x3, dann sind eben innen 9 Tiles."* Es waren mehr.
         *
         * Der Grund: die Reichweite geht sechs Zellen weit, und eine Flaeche
         * von 3x3 ist nur drei Zellen breit. Die Strasse auf der einen Seite
         * erreichte damit rechnerisch auch noch Zellen JENSEITS der Strasse
         * auf der anderen Seite - vier Zellen weit ins Freie, und das sah
         * aus wie herausquellende Kacheln.
         *
         * CS2 macht es genauso: ein Zonenblock endet an der naechsten
         * Strasse. Was dahinter liegt, gehoert zu deren Block, nicht mehr zu
         * diesem.
         */
        private static bool VerdecktEineAndereStrasse(
            IReadOnlyList<(float2 A, float2 B, bool LinksAn, bool RechtsAn)> strassen,
            int ausser, float2 von, float2 bis)
        {
            for (var k = 0; k < strassen.Count; k++)
            {
                if (k == ausser) continue;
                if (StreckenKreuzen(von, bis, strassen[k].A, strassen[k].B))
                    return true;
            }
            return false;
        }
    }
}
