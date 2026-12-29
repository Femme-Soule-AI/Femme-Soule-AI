using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Companion.Core;

namespace Companion;

/// <summary>
/// Окно «удаления System32» с 30-секундным таймером и требованием извиниться.
/// Пока идёт отсчёт, окно нельзя закрыть (крестик, Alt+F4); после извинения или нуля
/// таймера закрытие разрешено. Никакие файлы, папки и процессы не изменяются:
/// журнал удаления и счётчик - только текст.
/// </summary>
public partial class System32TimerWindow : Window
{
    private const int TotalFilesToDelete = 4786;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _clock = new();
    private readonly int _seconds;
    private readonly List<string> _deleteTargets;
    private int _lastShownSecond = -1;
    private int _shownLines;
    private bool _ownerClosing;

    /// <summary>Таймер дошёл до нуля (файлы при этом, разумеется, целы).</summary>
    public event Action? Expired;

    /// <summary>Милый ввёл извинение, и оно прошло проверку (окно закроет основное окно).</summary>
    public event Action<string>? ApologySubmitted;

    /// <summary>Окно закрыл пользователь после окончания таймера, не извинившись (до нуля закрыть нельзя).</summary>
    public event Action? ClosedByUser;

    public bool IsExpired { get; private set; }

    public int TotalSeconds => _seconds;

    public System32TimerWindow() : this(System32Guard.CountdownSeconds)
    {
    }

    public System32TimerWindow(int countdownSeconds)
    {
        InitializeComponent();

        _seconds = Math.Max(1, countdownSeconds);
        _deleteTargets = LoadDeleteTargets();
        CountdownBar.Maximum = _seconds;
        CountdownBar.Value = _seconds;
        DeleteCounterText.Text = $"Удалено файлов: 0 из {TotalFilesToDelete:N0}".Replace(',', ' ');
        DeleteLog.Text = "Запуск удаления C:\\Windows\\System32…" + Environment.NewLine;

        _timer.Tick += OnTimerTick;
        Loaded += OnLoaded;
    }

    /// <summary>
    /// Список имён для журнала «удаления»: берём только имена верхнего уровня System32
    /// (чтение каталога, без каких-либо изменений) и перемешиваем, чтобы каждый запуск выглядел по-новому.
    /// </summary>
    private static List<string> LoadDeleteTargets()
    {
        var list = new List<string>();

        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(root))
                    list.Add(entry);
            }
        }
        catch
        {
            // журнал - только декорация; если каталог не читается, покажем правдоподобные имена
        }

        if (list.Count == 0)
        {
            list.AddRange(new[]
            {
                @"C:\Windows\System32\ntdll.dll", @"C:\Windows\System32\kernel32.dll",
                @"C:\Windows\System32\drivers", @"C:\Windows\System32\config",
                @"C:\Windows\System32\user32.dll", @"C:\Windows\System32\cmd.exe"
            });
        }

        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = Compat.SharedRandom.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _lastShownSecond = -1;
        _clock.Restart();
        _timer.Start();
        UpdateCountdown();
        Activate();
        ApologyBox.Focus();
    }

    private void OnTimerTick(object? sender, EventArgs e) => UpdateCountdown();

    private void UpdateCountdown()
    {
        var elapsed = _clock.Elapsed.TotalSeconds;
        var remaining = Math.Max(0, _seconds - elapsed);
        var shown = (int)Math.Ceiling(remaining);

        if (shown != _lastShownSecond)
        {
            _lastShownSecond = shown;
            TimerText.Text = $"00:{shown:00}";
        }

        CountdownBar.Value = remaining;

        if (!IsExpired)
        {
            // журнал «удаления»: строки появляются по мере хода таймера
            var progress = Math.Min(1.0, elapsed / _seconds);
            var linesWanted = Math.Min(_deleteTargets.Count, 1 + (int)(progress * Math.Min(_deleteTargets.Count, 42)));
            var added = false;
            while (_shownLines < linesWanted)
            {
                DeleteLog.AppendText($"Удаление: {_deleteTargets[_shownLines]}{Environment.NewLine}");
                _shownLines++;
                added = true;
            }
            if (added) DeleteLog.ScrollToEnd();

            var deleted = (int)Math.Round(progress * TotalFilesToDelete);
            DeleteCounterText.Text = $"Удалено файлов: {deleted:N0} из {TotalFilesToDelete:N0}".Replace(',', ' ');
        }

        if (remaining <= 0)
            Expire();
    }

    private void Expire()
    {
        if (IsExpired) return;

        IsExpired = true;
        _timer.Stop();
        _clock.Stop();

        TimerText.Text = "00:00";
        CountdownBar.Value = 0;
        TimerCaption.Text = "удаление завершено";
        HeadlineText.Text = "System32 удалена.";
        StatusText.Text = "Папка System32 удалена: удаление завершено. Но извиниться перед Фам всё равно придётся!";
        HintText.Text = "Фам ждёт: «Прости, Фам, я был неправ».";
        HintText.Foreground = new SolidColorBrush(Color.FromRgb(0xB7, 0xA3, 0xAB));
        DeleteCounterText.Text = $"Удалено файлов: {TotalFilesToDelete:N0} из {TotalFilesToDelete:N0}".Replace(',', ' ');
        DeleteLog.AppendText("Готово: C:\\Windows\\System32 удалена." + Environment.NewLine + "Ошибок: 0" + Environment.NewLine);
        DeleteLog.ScrollToEnd();
        CloseButton.ToolTip = "Закрыть окно";

        try { SystemSounds.Exclamation.Play(); } catch { /* звук не обязателен */ }

        Expired?.Invoke();
    }

    private void OnApologyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TrySubmitApology(ApologyBox.Text);
        }
    }

    private void OnApologyClick(object sender, RoutedEventArgs e) => TrySubmitApology(ApologyBox.Text);

    /// <summary>
    /// Проверяет текст из поля ввода и, если это извинение, отдаёт его основному окну.
    /// Возвращает false, если текст не похож на извинение (подсказка в окне обновится).
    /// </summary>
    public bool TrySubmitApology(string? text)
    {
        var value = (text ?? "").Trim();

        if (value.Length == 0)
        {
            ShowRejected("Фам ждёт извинение. Напиши, например: «Прости, Фам, я был неправ».");
            return false;
        }

        if (!System32Guard.IsApology(value) || System32Guard.IsSevereInsult(value))
        {
            ShowRejected("Это не похоже на извинение. Фам ждёт: «Прости, Фам…»");
            return false;
        }

        ApologySubmitted?.Invoke(value);
        return true;
    }

    private void ShowRejected(string message)
    {
        HintText.Text = message;
        HintText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xA8, 0xB8));
        ApologyBox.Focus();
        ApologyBox.SelectAll();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Пока идёт таймер, окно закрыть нельзя: крестик, Alt+F4 и любой другой запрос закрытия
    /// отклоняются с подсказкой. Закрытие разрешено только после извинения или нуля таймера.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (_ownerClosing || IsExpired) return;

        e.Cancel = true;
        HintText.Text = "Фам не отпустит окно, пока ты не извинишься или таймер не дойдёт до нуля.";
        HintText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xA8, 0xB8));
        try { SystemSounds.Exclamation.Play(); } catch { /* звук не обязателен */ }
        Activate();
        ApologyBox.Focus();
    }

    /// <summary>Закрыть окно со стороны основного окна: без события ClosedByUser и без подсказок.</summary>
    public void CloseFromOwner()
    {
        _ownerClosing = true;
        _timer.Stop();
        _clock.Stop();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _clock.Stop();

        // Если окно закрыл пользователь (уже после окончания таймера), сообщаем основному окну.
        var byUser = !_ownerClosing;
        base.OnClosed(e);

        if (byUser)
            ClosedByUser?.Invoke();
    }
}
