using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using DreddZapret.Core;

namespace DreddZapret;

public partial class App : Application
{
    private Mutex? _single;

    /// <summary>Запуск после самообновления: показать «обновлено до …».</summary>
    public static bool JustUpdated { get; private set; }

    /// <summary>Второй запуск сигналит первому через это событие — тот показывает окно.</summary>
    public const string ShowEventName = "DreddZapret.ShowWindow";

    protected override void OnStartup(StartupEventArgs e)
    {
        // --after-update <pid>: старая версия ещё закрывается — дождёмся её, иначе не отпустит мьютекс
        var args = e.Args;
        var idx = Array.IndexOf(args, "--after-update");
        if (idx >= 0)
        {
            JustUpdated = true;
            if (idx + 1 < args.Length && int.TryParse(args[idx + 1], out var pid))
            {
                try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); }
                catch { /* уже закрылась */ }
            }
        }
        Updater.CleanupSelfUpdate();

#if UITEST
        const bool first = true;
#else
        _single = new Mutex(true, "DreddZapret.SingleInstance", out var first);
#endif
        if (!first)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set(); // уже запущенная копия покажет своё окно
            }
            catch
            {
                MessageBox.Show("DreddZapret уже запущен — ищи иконку в трее (справа внизу, у часов).", "DreddZapret");
            }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, a) =>
        {
            MessageBox.Show(a.Exception.Message, "DreddZapret — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };
        base.OnStartup(e);
    }
}
