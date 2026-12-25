using System;
using System.IO;
using System.Threading;
using Colossal.Logging;

namespace ParkingLotTool.Tools
{
    /**
     * DIE LOGDATEI BLEIBT OFFEN (BUG-41, 2026-12-25).
     *
     * CS2 oeffnet und schliesst eine Logdatei von sich aus bei JEDER Zeile.
     * Liest ein anderes Programm sie in dem Moment - ein gewoehnlicher Leser
     * genuegt, etwa Skyve beim Kopieren der Logs -, schluckt
     * `UnityLogger.Open` den Fehler, `Internal_WriteStream` wirft eine
     * NullReferenceException, und CS2 zeigt sie dem Spieler als Fehlerfenster
     * mit UNSEREN Klassen im Stack. Beim Start schreibt PLT rund 600 Zeilen;
     * im Spiel nachgestellt kamen 34 Fehler in einem Start.
     *
     * Ein `try` um unsere Aufrufe hilft nicht: CS2 faengt den Fehler selbst
     * (`CustomLogHandler.LogFormat`) und meldet ihn dort. Es darf also gar
     * nicht erst zum erneuten Oeffnen kommen. Offen gehalten wird die Datei
     * mit FileShare.ReadWrite wie Player.log - kopieren und mitlesen geht.
     */
    public static class ParkingLotLogdatei
    {
        private const int Versuche = 50;
        private const int PauseMs = 10;

        public static ILog HalteOffen(ILog log)
        {
            log.keepStreamOpen = true;
            // Bleibt das eine erste Oeffnen. Solange unser eigener Griff die
            // Datei zum Schreiben offen haelt, kommt kein sperrender Leser
            // hinein - die erste Zeile oeffnet sie also sicher. Pruefen und
            // spaeter schreiben reichte nicht: im Spiel lagen zwischen beidem
            // Millisekunden, und genau dort kam der letzte Fehler (13:20 Uhr).
            for (var i = 0; i < Versuche; i++)
            {
                using (var griff = Oeffne(log.logPath))
                    if (griff != null)
                    {
                        log.Info("PLT-Log: Datei bleibt bis zum Beenden offen.");
                        return log;
                    }
                Thread.Sleep(PauseMs);
            }
            // Dauerhaft gesperrt oder kein Schreibrecht: ein Start ohne PLT-Log
            // ist besser als ein Fehlerfenster je Zeile.
            log.effectivenessLevel = Level.Disabled;
            return log;
        }

        private static FileStream Oeffne(string pfad)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pfad));
                return new FileStream(pfad, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
