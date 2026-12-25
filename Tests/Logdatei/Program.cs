using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Colossal.Logging;
using ParkingLotTool.Tools;

/**
 * BUG-41: der ganze Weg `log.Info` -> CustomLogHandler -> Datei mit der echten
 * Colossal.Logging.dll. Gezaehlt wird `UnityLogger.OnException` - das Ereignis,
 * aus dem CS2 das Fehlerfenster macht.
 */
static class Test
{
    static int _pruefungen, _fehler, _fenster, _nullreferenzen;

    static void Pruefe(bool ok, string text)
    {
        _pruefungen++;
        if (ok) return;
        _fehler++;
        Console.WriteLine("FEHLER: " + text);
    }

    static int Main()
    {
        var ordner = Path.Combine(Path.GetTempPath(), "plt-logdatei-" + Environment.ProcessId);
        UnityEngine.Application.persistentDataPath = ordner;
        try { Lauf(); }
        finally { LogManager.ReleaseResources(); Directory.Delete(ordner, true); }
        Console.WriteLine($"LOGDATEI: {_pruefungen} Pruefungen, {_fehler} Fehler (echter CS2-Logger, bis zum Fehlerfenster-Ereignis).");
        return _fehler == 0 ? 0 : 1;
    }

    static int Fenster(Action a) { var vorher = _fenster; a(); return _fenster - vorher; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Lauf()
    {
        UnityLogger.OnException += (e, _) =>
        {
            Interlocked.Increment(ref _fenster);
            if (e is NullReferenceException) Interlocked.Increment(ref _nullreferenzen);
            else Console.WriteLine("Anderer Fehler: " + e.GetType().Name + " - " + e.Message.Split('\n')[0]);
        };

        // Gegenprobe: ohne Schutz muss der Fehler kommen - sonst prueft der Rest nichts.
        var ohne = LogManager.GetLogger("Ohne").SetShowsErrorsInUI(false);
        var nackt = Fenster(() => Gestoert(ohne, 600));
        Pruefe(nackt > 0 && nackt == _nullreferenzen, "Ohne Schutz kam nicht die gemeldete NullReferenceException - der Fall wird nicht mehr getroffen");

        // Der Stoerer laeuft schon VOR dem ersten Oeffnen, wie im Spieltest.
        ILog mit = null;
        var kopien = 0;
        var offen = Fenster(() => Gestoert(() => mit = ParkingLotLogdatei.HalteOffen(LogManager.GetLogger("Mit").SetShowsErrorsInUI(false)), 600, () =>
        {
            File.Copy(mit.logPath, mit.logPath + ".kopie", true); // wie Skyve
            using var leser = new StreamReader(new FileStream(mit.logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); // wie das Meldepaket
            if (leser.ReadToEnd().Contains("zeile-599")) kopien++;
        }));
        Pruefe(offen == 0, offen + " Fehlerfenster trotz offener Datei");
        Pruefe(kopien == 1, "Offene Datei laesst sich nicht kopieren/mitlesen oder ist unvollstaendig");
        mit.Dispose();
        var da = File.ReadAllLines(mit.logPath).Count(z => z.Contains("zeile-"));
        Pruefe(da == 600, "Mit Schutz stehen " + da + " von 600 Zeilen im Log");

        // Das erste Oeffnen ist der heikle Moment - deshalb viele Starts.
        var starts = Fenster(() =>
        {
            for (var n = 0; n < 40; n++)
            {
                var name = "Start" + n;
                Gestoert(() => ParkingLotLogdatei.HalteOffen(LogManager.GetLogger(name).SetShowsErrorsInUI(false)), 3, null, name);
            }
        });
        Pruefe(starts == 0, starts + " Fehlerfenster bei 40 gestoerten Starts");

        // Dauerhaft gesperrt: kein Fehlerfenster, kein Haengenbleiben.
        var pfad = Path.Combine(LogManager.kDefaultLogPath, "Gesperrt.log");
        File.WriteAllText(pfad, "");
        using (new FileStream(pfad, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var uhr = System.Diagnostics.Stopwatch.StartNew();
            var gesperrt = Fenster(() =>
            {
                var log = ParkingLotLogdatei.HalteOffen(LogManager.GetLogger("Gesperrt").SetShowsErrorsInUI(false));
                for (var i = 0; i < 100; i++) { log.Info("x"); log.Error("x"); log.Error(new Exception("x"), "x"); }
            });
            Pruefe(gesperrt == 0, gesperrt + " Fehlerfenster bei dauerhaft gesperrter Datei");
            Pruefe(uhr.ElapsedMilliseconds < 3000, "Warten auf die gesperrte Datei dauert " + uhr.ElapsedMilliseconds + " ms");
        }
        Console.WriteLine($"600 Zeilen bei mitlesendem Programm: ohne Schutz {nackt} Fehlerfenster, mit Schutz {offen}.");
    }

    static void Gestoert(ILog log, int zeilen) => Gestoert(() => log, zeilen, null);

    static void Gestoert(Func<ILog> hole, int zeilen, Action zwischendurch, string datei = "Mit")
    {
        var halt = false;
        var stoerer = new Thread(() =>
        {
            while (!Volatile.Read(ref halt))
            {
                foreach (var p in new[] { datei, "Ohne" })
                    try { using (new FileStream(Path.Combine(LogManager.kDefaultLogPath, p + ".log"), FileMode.Open, FileAccess.Read, FileShare.Read)) Thread.Sleep(4); } catch (IOException) { }
                Thread.Sleep(2);
            }
        });
        Directory.CreateDirectory(LogManager.kDefaultLogPath);
        File.WriteAllText(Path.Combine(LogManager.kDefaultLogPath, datei + ".log"), "alter Lauf");
        stoerer.Start();
        Thread.Sleep(30);
        var log = hole();
        Thread.Sleep(100); // Im Spiel vergeht Zeit bis zur ersten Zeile (Starttest 13:20 Uhr).
        for (var i = 0; i < zeilen; i++) { log.Info("zeile-" + i); if (i % 5 == 0) Thread.Sleep(1); }
        zwischendurch?.Invoke();
        Volatile.Write(ref halt, true);
        stoerer.Join();
    }
}
