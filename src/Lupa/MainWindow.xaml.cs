using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Lupa.Core;

namespace Lupa;

/// <summary>
/// A diagnostic instrument in four pages: Summary (the verdict, where the evidence points, every day on record,
/// the reasoning), Events, Hardware and Changes. "Simple" speaks everyday words; "Technical" shows codes,
/// drivers and all of the reasoning. Everything else is in the rail's Options menu.
/// </summary>
public partial class MainWindow : Window
{
    public bool AllowClose { get; set; }

    /// <summary>Raised when closing the window only hid it: Lupa goes on in the tray.</summary>
    public event Action? HiddenToTray;

    private sealed record NavEntry(string Glyph, string Label, string Status, Visibility LabelVisibility);
    private sealed record Row(CrashEvent Event, string Title, string Sub, string When, Brush Tint, IReadOnlyList<CrashEvent>? Group = null)
    {
        public string Spoken => Sub.Length > 0 ? $"{Title}, {Sub}, {When}" : $"{Title}, {When}";
        public Visibility SubVisibility => Sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    /// <summary>A reason split for scanning: its first clause in weight, the rest under it.</summary>
    private sealed record Reason(string Lead, string Rest)
    {
        public Visibility RestVisibility => Rest.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public static Reason Of(string text)
        {
            int cut = -1;
            foreach (var sep in new[] { ": ", ". ", " — ", "; " })
            {
                int i = text.IndexOf(sep, StringComparison.Ordinal);
                if (i >= 16 && (cut < 0 || i < cut)) cut = i;
            }
            if (cut < 0 || cut > 140) return new Reason(text, "");
            string lead = text[..cut].TrimEnd('.', ':', ';');
            string rest = text[(cut + 1)..].TrimStart(' ', '—', ' ');
            return new Reason(lead, rest.Length > 0 ? char.ToUpper(rest[0]) + rest[1..] : "");
        }
    }
    private sealed record HwRow(string Glyph, string Part, string State, Brush Tint, string Text);
    private sealed record ChangeRow(string When, string Kind, string Name, string Flag, string Around, string AroundTip)
    {
        public Visibility FlagVisibility => Flag.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Snapshot? _real, _current;
    private bool _demo, _technical, _allReasons, _narrowEvents, _railCollapsed;
    private Verdict? _verdict;
    private IReadOnlyList<string> _notes = [];
    private IReadOnlyList<CrashEvent> _shown = [];
    /// <summary>App crashes, app hangs and service crashes: their own list, never part of the verdict.</summary>
    private IReadOnlyList<CrashEvent> _apps = [];
    /// <summary>Which list the Events page shows: 0 crashes, 1 warnings, 2 apps.</summary>
    private int _filter;
    private IReadOnlyList<ChangeSuspect> _linked = [];
    private DateTime _historyStart;
    private Brush? _tint;

    // Every colour is read from the Windows theme when it is drawn, so light, dark and the accent colour all follow Windows.
    private Brush R(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
    private Brush Red => R("SystemFillColorCriticalBrush", Color.FromRgb(0xE8, 0x4C, 0x3D));
    private Brush Amber => R("SystemFillColorCautionBrush", Color.FromRgb(0xE0, 0x9B, 0x2D));
    private Brush Green => R("SystemFillColorSuccessBrush", Color.FromRgb(0x3F, 0xA8, 0x5C));
    private Brush Accent => R("AccentFillColorDefaultBrush", Color.FromRgb(0x00, 0x78, 0xD4));
    private Brush Ink => R("TextFillColorPrimaryBrush", Colors.White);
    private Brush Ink2 => R("TextFillColorSecondaryBrush", Colors.Gray);
    private Brush Ink3 => R("TextFillColorTertiaryBrush", Colors.Gray);
    private Brush Muted => Ink3;
    private Brush HairBrush => R("CardStrokeColorDefaultBrush", Colors.Gray);
    private Brush Track => R("ControlStrongStrokeColorDisabledBrush", Colors.Gray);
    private Brush CellEmpty => R("ControlStrongStrokeColorDisabledBrush", Colors.Gray);
    private static readonly FontFamily Figures = new("Segoe UI Variable Display, Segoe UI");

    private static TextBlock Figure(string text, double size)
    {
        var t = new TextBlock { Text = text, FontFamily = Figures, FontSize = size };
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    public MainWindow()
    {
        InitializeComponent();
        _technical = SeenStore.Load(SeenStore.DefaultPath).Technical;
        ModeLabel.Text = Loc.T("Explanations", "Anlatım");
        ModePlain.Content = Loc.T("Simple", "Basit");
        ModeTech.Content = Loc.T("Technical", "Teknik");
        ModePlain.ToolTip = Loc.T("Everyday words.", "Gündelik dil.");
        ModeTech.ToolTip = Loc.T("Stop codes, drivers, evidence and all of the reasoning.", "Durdurma kodları, sürücüler, kanıt ve tüm gerekçeler.");
        (_technical ? ModeTech : ModePlain).IsChecked = true;
        LastRead.Text = Loc.T("reading…", "okunuyor…");
        RefreshButton.ToolTip = Loc.T("Read again (F5)", "Yeniden oku (F5)");
        AutomationProperties.SetName(RefreshButton, Loc.T("Refresh", "Yenile"));

        StepLabel.Text = Loc.T("First step", "İlk adım");
        Tried.Content = Loc.T("I tried this", "Bunu denedim");
        Tried.ToolTip = Loc.T("In a week, Lupa compares the crashes from now on with those before and tells you whether this step worked.", "Bir hafta sonra Lupa bundan sonraki çökmeleri öncekilerle karşılaştırır ve bu adımın işe yarayıp yaramadığını söyler.");
        ExportButton.Content = Loc.T("Save report", "Raporu kaydet");
        ExportButton.ToolTip = Loc.T("A text file for a forum or a repair shop. Your user name and PC name are left out.", "Forum ya da teknik servis için metin dosyası. Kullanıcı adın ve bilgisayar adın yazılmaz.");
        CausesTitle.Text = Loc.T("Where the evidence points", "Kanıtlar nereyi gösteriyor");
        CausesNote.Text = Loc.T("The last 30 days' evidence, weighed. Not a probability.",
                                "Son 30 günün kanıtı, tartılmış hali. Olasılık değil.");
        ReadoutTitle.Text = Loc.T("Last 30 days", "Son 30 gün");
        WhyTitle.Text = Loc.T("Why Lupa thinks so", "Lupa neden böyle düşünüyor");
        DemoText.Text = Loc.T("Example data — not your PC.", "Örnek veri — senin bilgisayarın değil.");
        DemoBack.Content = Loc.T("Back to my PC", "Bilgisayarıma dön");

        EventsTitle.Text = Loc.T("Events", "Olaylar");
        EventsLede.Text = Loc.T("Every stop Windows recorded, newest first. Pick one to see what it means.", "Windows'un kaydettiği her kapanma, en yenisi üstte. Ne anlama geldiğini görmek için birini seç.");
        EmptyText.Text = Loc.T("Windows has no blue screens, sudden resets or hardware errors on record.", "Windows'ta kayıtlı mavi ekran, ani kapanma ya da donanım hatası yok.");
        DemoButton.Content = Loc.T("See an example", "Örnek göster");
        Back.Content = "←  " + Loc.T("All events", "Tüm olaylar");
        DCauseLabel.Text = Loc.T("Likely cause", "Olası neden");
        DMeaningLabel.Text = Loc.T("What it means", "Ne anlama gelir");
        DAdviceLabel.Text = Loc.T("What to try", "Ne denenmeli");
        DTechLabel.Text = Loc.T("Technical details", "Teknik ayrıntılar");
        DDump.Content = Loc.T("Show crash dump", "Döküm dosyasını göster");
        DCopy.Content = Loc.T("Copy details", "Ayrıntıları kopyala");
        DCopy.ToolTip = Loc.T("For an email, a forum post or a support ticket.", "E-posta, forum ya da destek talebi için.");
        DetailBox.Visibility = Visibility.Hidden;

        HardwareTitle.Text = Loc.T("Hardware", "Donanım");
        HardwareLede.Text = Loc.T("What each part of the PC reported in the last 30 days. Errors the hardware corrected itself are early warnings.",
                                  "Bilgisayarın her parçasının son 30 günde bildirdikleri. Donanımın kendi düzelttiği hatalar erken uyarıdır.");
        ChangesTitle.Text = Loc.T("Changes", "Değişiklikler");
        ChangesLede.Text = Loc.T("Drivers, Windows updates and apps installed while the record runs. A change is flagged only when crashes became clearly more frequent after it.",
                                 "Kayıt süresince kurulan sürücüler, Windows güncellemeleri ve uygulamalar. Bir değişiklik yalnızca sonrasında çökmeler belirgin biçimde sıklaştıysa işaretlenir.");

        LabelSettings();
        ApplyBrand();
        AutoUpdate.Available += rel => Dispatcher.BeginInvoke(() => OfferUpdate(rel));
        BuildNav();
        Nav.SelectedIndex = 0;
        KeyDown += OnKey;
        // Windows switched light/dark or the accent colour: draw everything again with the new colours.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color or Microsoft.Win32.UserPreferenceCategory.VisualStyle)
                Dispatcher.BeginInvoke(() => { ApplyBrand(); if (_current is not null) Render(_current); }, System.Windows.Threading.DispatcherPriority.Background);
        };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) OnRefresh(this, e);
        else if (e.Key is Key.Escape or Key.BrowserBack && _narrowEvents && Back.IsVisible) OnBack(this, e);
    }

    // ---- navigation ----

    private void BuildNav()
    {
        int sel = NavSettings.SelectedIndex == 0 ? -1 : Math.Max(0, Nav.SelectedIndex);
        var label = _railCollapsed ? Visibility.Collapsed : Visibility.Visible;
        int stops = _shown.Count(e => e.IsStop), warn = _shown.Count(e => !e.IsStop);
        int hw = _shown.Count(e => e.Time >= DateTime.Now.AddDays(-Summary.RecentDays) && e.Kind is CrashKind.HardwareError or CrashKind.GpuReset or CrashKind.DiskError);
        Nav.ItemsSource = new[]
        {
            new NavEntry("", Loc.T("Summary", "Özet"), "", label),
            new NavEntry("", Loc.T("Events", "Olaylar"), _current is null ? "" : $"{stops + warn}", label),
            new NavEntry("", Loc.T("Hardware", "Donanım"), _current is null || hw == 0 ? "" : $"{hw}", label),
            new NavEntry("", Loc.T("Changes", "Değişiklikler"), _current is null ? "" : $"{_current.Changes.Count}", label),
        };
        Nav.SelectedIndex = sel;
        bool settings = NavSettings.SelectedIndex == 0;
        NavSettings.ItemsSource = new[] { new NavEntry("\uE713", Loc.T("Settings", "Ayarlar"), "", label) };
        if (settings) NavSettings.SelectedIndex = 0;
    }

    private void OnNavigate(object sender, SelectionChangedEventArgs e)
    {
        int i = Nav.SelectedIndex;
        if (i < 0) return;
        NavSettings.SelectedIndex = -1;
        ShowOnly(i);
    }

    private void OnNavigateSettings(object sender, SelectionChangedEventArgs e)
    {
        if (NavSettings.SelectedIndex != 0) return;
        Nav.SelectedIndex = -1;
        LoadSettings();
        ShowOnly(4);
    }

    private void ShowOnly(int i)
    {
        PageSettings.Visibility = i == 4 ? Visibility.Visible : Visibility.Collapsed;
        PageSummary.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageEvents.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageHardware.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageChanges.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        if (i == 0) DrawScope();
    }

    // ---- data ----

    /// <summary>Shows a fresh read of this PC (ignored while the example is on screen; it is kept for "Back to my PC").</summary>
    public void ShowSnapshot(Snapshot snap)
    {
        _real = snap;
        if (!_demo) Render(snap);
    }

    private void Render(Snapshot snap)
    {
        _current = snap;
        var sorted = snap.Events.OrderByDescending(e => e.Time).ToList();
        var now = DateTime.Now;
        _shown = sorted;
        _apps = snap.Apps.OrderByDescending(e => e.Time).ToList();
        _historyStart = snap.HistoryStart;
        _linked = ChangeCorrelation.Find(sorted, snap.Changes, snap.HistoryStart, now);
        var notes = Diagnosis.Explain(sorted, now, snap.MemoryTests).Concat(Diagnosis.ChangeNotes(_linked)).ToList();
        var shift = _linked.Count == 0 ? RateShiftDetector.Find(sorted, snap.HistoryStart, now) : null;
        notes.AddRange(Diagnosis.ShiftNotes(shift));
        int locked = _demo ? 0 : EventSource.LockedDumps;
        if (locked > 0 && Autostart.IsPackaged)
            notes.Add(Loc.T($"Windows lets only administrators open the {locked} newest crash dump(s). Stop codes still come from the log, but the driver at fault can't be found without them.",
                            $"Windows en yeni {locked} döküm dosyasını yalnız yöneticilerin açmasına izin veriyor. Durdurma kodları yine günlükten okunuyor ama bu dosyalar açılmadan suçlu sürücü bulunamaz."));
        _notes = notes;
        _verdict = Summary.Decide(sorted, now, snap.MemoryTests);

        ShowVerdict(_verdict);
        ShowAttempt();
        ShowCauses(Causes.Split(sorted, now, snap.MemoryTests));
        ShowReadouts(sorted, now);
        DrawScope();
        ShowReasons();
        ShowLists();
        ShowHardware(sorted, now, snap.MemoryTests);
        ShowChanges(snap.Changes, shift);
        BuildNav();

        LastRead.Text = _demo ? Loc.T("Example data", "Örnek veri") : Loc.T($"Updated {DateTime.Now:HH:mm}", $"Güncellendi {DateTime.Now:HH:mm}");
        Watching.Text = _demo ? Loc.T("Not your PC", "Senin bilgisayarın değil") : Loc.T("Watching for crashes", "Çökmeler izleniyor");
        WatchDot.Fill = _demo ? Ink3 : Green;
        Since.Text = Loc.T($"Records from {snap.HistoryStart:d MMM yyyy}", $"Kayıt başlangıcı {snap.HistoryStart:d MMM yyyy}");
        DemoBanner.Visibility = _demo ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- summary: the verdict ----

    private void ShowVerdict(Verdict v)
    {
        _tint = v.Level switch { VerdictLevel.Calm => Green, VerdictLevel.Warning => Amber, _ => Red };
        Headline.Text = v.Headline;
        FirstStep.Text = v.FirstStep;
        StepLabel.Text = v.Level == VerdictLevel.Calm ? Loc.T("Nothing to do", "Yapılacak bir şey yok") : Loc.T("First step", "İlk adım");
        Tried.Visibility = v.Level != VerdictLevel.Calm && !_demo ? Visibility.Visible : Visibility.Collapsed;

        int level = v.Confidence switch { Confidence.Strong => 3, Confidence.Moderate => 2, Confidence.Weak => 1, _ => 0 };
        EvidenceBar.Children.Clear();
        for (int i = 1; i <= 3; i++)
            EvidenceBar.Children.Add(new Rectangle { Width = 24, Height = 4, RadiusX = 1, RadiusY = 1, Margin = new Thickness(0, 0, 4, 0), Fill = i <= level ? _tint : Track });
        EvidenceText.Text = v.Confidence is { } c
            ? $"{Summary.ConfidenceName(c)} · {Loc.T("last 30 days", "son 30 gün")}"
            : Loc.T("Based on the last 30 days", "Son 30 güne göre");
        EvidenceBar.Visibility = level > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(Headline, $"{v.Headline}. {EvidenceText.Text}");
    }

    private void ShowAttempt()
    {
        var last = _demo ? null : SeenStore.Load(SeenStore.DefaultPath).Attempts.LastOrDefault();
        AttemptText.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        if (last is not null) AttemptText.Text = AttemptResult.Of(last, _shown, _historyStart, DateTime.Now).Text;
    }

    private void OnTried(object sender, RoutedEventArgs args)
    {
        if (_verdict is null || _demo) return;
        var store = SeenStore.Load(SeenStore.DefaultPath);
        store.Attempts.Add(new Attempt(DateTime.Now, _verdict.FirstStep.Length > 90 ? _verdict.FirstStep[..90].TrimEnd() + "…" : _verdict.FirstStep));
        if (store.Attempts.Count > 20) store.Attempts.RemoveAt(0);
        try { store.Save(SeenStore.DefaultPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Attempt not saved: " + e.Message); }
        ShowAttempt();
    }

    // ---- summary: evidence, figures, days, reasons ----

    private void ShowCauses(IReadOnlyList<CauseShare> split)
    {
        CausesList.Children.Clear();
        if (split.Count == 0)
        {
            CausesList.Children.Add(new TextBlock { Text = Loc.T("Nothing on record to weigh.", "Değerlendirilecek bir kayıt yok."), Foreground = Ink2, FontSize = 14 });
            return;
        }
        for (int i = 0; i < Math.Min(5, split.Count); i++)
        {
            var s = split[i];
            var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            var name = new TextBlock { Text = Causes.Name(s.Kind), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = i == 0 ? Ink : Ink2 };
            var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center };
            track.Children.Add(new Rectangle { Fill = Track, RadiusX = 1, RadiusY = 1, Opacity = 0.5 });
            var fill = new Rectangle { Fill = i == 0 ? Accent : Ink3, RadiusX = 1, RadiusY = 1, HorizontalAlignment = HorizontalAlignment.Left };
            track.Children.Add(fill);
            track.SizeChanged += (_, e) => fill.Width = Math.Max(3, e.NewSize.Width * s.Share);
            var pct = Figure($"{s.Share * 100:0}%", 14);
            pct.HorizontalAlignment = HorizontalAlignment.Right; pct.VerticalAlignment = VerticalAlignment.Center; pct.Foreground = i == 0 ? Ink : Ink2;
            Grid.SetColumn(track, 1); Grid.SetColumn(pct, 2);
            g.Children.Add(name); g.Children.Add(track); g.Children.Add(pct);
            if (_technical) g.ToolTip = Loc.T($"{s.Signals} signal(s)", $"{s.Signals} işaret");
            AutomationProperties.SetName(g, $"{Causes.Name(s.Kind)} {s.Share * 100:0}%");
            CausesList.Children.Add(g);
        }
    }

    /// <summary>The last 30 days in one line of figures; each marker has the colour of its mark on the scope.</summary>
    private void ShowReadouts(IReadOnlyList<CrashEvent> events, DateTime now)
    {
        var recent = events.Where(e => e.Time >= now.AddDays(-Summary.RecentDays)).ToList();
        Readouts.Children.Clear();
        var items = new[]
        {
            (CrashKind.BlueScreen, Loc.T("blue screens", "mavi ekran"), Red),
            (CrashKind.SuddenReset, Loc.T("sudden resets", "ani kapanma"), Amber),
            (CrashKind.PowerButton, Loc.T("forced power-offs", "zorla kapatma"), Amber),
            (CrashKind.HardwareError, Loc.T("hardware errors", "donanım hatası"), Red),
            (CrashKind.GpuReset, Loc.T("graphics resets", "ekran kartı sıfırlama"), Ink3),
            (CrashKind.DiskError, Loc.T("disk errors", "disk hatası"), Ink3),
        };
        foreach (var (kind, label, tint) in items)
        {
            int n = recent.Count(e => e.Kind == kind);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 32, 4) };
            item.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = n > 0 ? tint : Brushes.Transparent, Stroke = n > 0 ? null : HairBrush, StrokeThickness = 1,
                                            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var figure = Figure(n.ToString(), 20);
            figure.FontWeight = FontWeights.SemiBold; figure.Foreground = n > 0 ? Ink : Ink3; figure.VerticalAlignment = VerticalAlignment.Center;
            item.Children.Add(figure);
            item.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = Ink2, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(item, $"{label}: {n}");
            Readouts.Children.Add(item);
        }
    }

    private static string StopsWord(int n) => Loc.T(n == 1 ? "1 stop" : $"{n} stops", $"{n} kapanma");

    private void OnScopeSize(object sender, SizeChangedEventArgs e)
    {
        bool wider = Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5;
        bool taller = sender == VerdictBlock && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5;
        if (wider || taller) DrawScope();
    }

    /// <summary>The colour of an event's mark: red for a blue screen or fatal hardware error, amber for a reset, muted for a warning.</summary>
    private Brush MarkTint(CrashEvent e) => e.Kind switch
    {
        CrashKind.BlueScreen => Red,
        CrashKind.HardwareError when e.IsStop => Red,
        CrashKind.SuddenReset or CrashKind.PowerButton => Amber,
        _ => Ink3,
    };

    /// <summary>
    /// The scope: every day on record as a thin line (a stop rises from it, a warning sits under it), and a loupe over the
    /// last 30 days, drawing them magnified. Thin focus lines tie the 30 days on the line to the loupe. This is the page's
    /// one picture, and it is the data itself: Lupa looks closely at the recent past.
    /// </summary>
    private void DrawScope()
    {
        Scope.Children.Clear();
        double w = ScopeHost.ActualWidth;
        if (w <= 0 || _current is null) return;

        var today = DateTime.Today;
        var start = _historyStart.Date < today.AddDays(-29) ? _historyStart.Date : today.AddDays(-29);
        int total = (int)(today - start).TotalDays + 1;
        // The loupe on the right, the verdict beside it; on a narrow column the loupe gives way and the verdict takes the row.
        bool loupe = w >= 560;
        double D = loupe ? Math.Clamp(w * 0.24, 160, 216) : 0, rad = D / 2;
        double cx = w - rad - 2, cy = rad + 4;
        double verdictWidth = loupe ? w - D - 48 : w;
        if (double.IsNaN(VerdictBlock.Width) || Math.Abs(VerdictBlock.Width - verdictWidth) > 0.5) VerdictBlock.Width = verdictWidth;
        double baseY = Math.Max(loupe ? D + 48 : 0, VerdictBlock.ActualHeight + 48);
        Scope.Width = w;
        Scope.Height = baseY + 56;
        double X(DateTime day) => (day - start).TotalDays / total * w;

        var byDay = _shown.GroupBy(e => e.Time.Date).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Time).ToList());
        var focusFrom = today.AddDays(-29);

        Line Hair(double x1, double y1, double x2, double y2, Brush b, double t = 1) =>
            new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = b, StrokeThickness = t, SnapsToDevicePixels = true };
        void Add(UIElement el, double left = double.NaN, double top = double.NaN)
        {
            if (!double.IsNaN(left)) Canvas.SetLeft(el, left);
            if (!double.IsNaN(top)) Canvas.SetTop(el, top);
            Scope.Children.Add(el);
        }

        // The record: one line, the 30 days in focus drawn heavier.
        Add(Hair(0, baseY, w, baseY, HairBrush));
        Add(Hair(X(focusFrom), baseY, w, baseY, Accent, 2));
        for (var day = start; day <= today; day = day.AddDays(1))
        {
            if (!byDay.TryGetValue(day, out var list)) continue;
            double x = X(day) + w / total / 2;
            var stops = list.Where(e => e.IsStop).ToList();
            if (stops.Count > 0)
                Add(Hair(x, baseY - 1, x, baseY - Math.Min(32, 10 + 6 * (stops.Count - 1)), MarkTint(stops[^1]), 2));
            else
                Add(new Ellipse { Width = 3, Height = 3, Fill = Ink3 }, x - 1.5, baseY + 5);
        }

        // Months under the line, never crowding each other or the loupe's caption.
        double lastX = -999;
        for (var m = new DateTime(start.Year, start.Month, 1).AddMonths(1); m <= today; m = m.AddMonths(1))
        {
            double x = X(m);
            if (x - lastX < 48 || x > w - 40) continue;
            Add(Hair(x, baseY, x, baseY + 4, HairBrush));
            Add(new TextBlock { Text = m.ToString("MMM"), FontSize = 12, Foreground = Ink3 }, x + 4, baseY + 8);
            lastX = x;
        }
        Add(new TextBlock { Text = Loc.T($"Everything on record, from {_historyStart:d MMMM yyyy}", $"Tüm kayıt, {_historyStart:d MMMM yyyy} tarihinden bugüne"), FontSize = 12, Foreground = Ink2 }, 0, baseY - 24);
        var key = new StackPanel { Orientation = Orientation.Horizontal };
        void KeyItem(UIElement mark, string text)
        {
            key.Children.Add(mark);
            key.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = Ink3, Margin = new Thickness(8, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        KeyItem(new Rectangle { Width = 2, Height = 12, Fill = Red, VerticalAlignment = VerticalAlignment.Center }, Loc.T("blue screen", "mavi ekran"));
        KeyItem(new Rectangle { Width = 2, Height = 12, Fill = Amber, VerticalAlignment = VerticalAlignment.Center }, Loc.T("sudden reset or power-off", "ani kapanma ya da zorla kapatma"));
        KeyItem(new Ellipse { Width = 4, Height = 4, Fill = Ink3, VerticalAlignment = VerticalAlignment.Center }, Loc.T("warning: the PC kept running", "uyarı: bilgisayar çalışmaya devam etti"));
        Add(key, 0, baseY + 32);

        if (!loupe) return;

        // Focus lines from the 30 days on the line to the loupe.
        double a = 50 * Math.PI / 180;
        Add(Hair(X(focusFrom), baseY, cx - rad * Math.Cos(a), cy + rad * Math.Sin(a), Ink3));
        Add(Hair(w, baseY, cx + rad * Math.Cos(a), cy + rad * Math.Sin(a), Ink3));

        // The loupe: glass, the 30 days magnified inside, a graduated ring.
        var glassTint = ((SolidColorBrush)Accent).Color;
        Add(new Ellipse { Width = D, Height = D, Fill = R("LayerFillColorDefaultBrush", Colors.Transparent) }, cx - rad, cy - rad);
        Add(new Ellipse { Width = D, Height = D, Fill = new SolidColorBrush(Color.FromArgb(0x12, glassTint.R, glassTint.G, glassTint.B)) }, cx - rad, cy - rad);
        var inside = new Canvas { Width = D, Height = D, Clip = new EllipseGeometry(new Point(rad, rad), rad - 3, rad - 3) };
        Canvas.SetLeft(inside, cx - rad); Canvas.SetTop(inside, cy - rad);
        double ly = rad + rad * 0.30, pad = 24, slot = (D - 2 * pad) / 30;
        inside.Children.Add(Hair(0, ly, D, ly, HairBrush));
        inside.Children.Add(Hair(rad, 0, rad, D, new SolidColorBrush(Color.FromArgb(0x10, glassTint.R, glassTint.G, glassTint.B))));
        for (int i = 0; i < 30; i++)
        {
            var day = focusFrom.AddDays(i);
            double x = pad + slot * (i + 0.5);
            inside.Children.Add(Hair(x, ly, x, ly + (day.DayOfWeek == DayOfWeek.Monday ? 5 : 2), HairBrush));
            if (!byDay.TryGetValue(day, out var list)) continue;
            int k = 0;
            foreach (var e in list.Where(e => e.IsStop))
            {
                double bw = Math.Max(3, slot - 2), bh = 16;
                var mark = new Rectangle { Width = bw, Height = bh, RadiusX = 1, RadiusY = 1, Fill = MarkTint(e), ToolTip = $"{e.Time:d MMM HH:mm} · {Loc.KindName(e.Kind)}" };
                Canvas.SetLeft(mark, x - bw / 2); Canvas.SetTop(mark, ly - 2 - bh - k * (bh + 2));
                inside.Children.Add(mark);
                k++;
            }
            if (list.Any(e => !e.IsStop))
            {
                var warn = new Ellipse { Width = 4, Height = 4, Stroke = Ink3, StrokeThickness = 1 };
                Canvas.SetLeft(warn, x - 2); Canvas.SetTop(warn, ly + 8);
                inside.Children.Add(warn);
            }
        }
        Scope.Children.Add(inside);
        for (int i = 0; i < 48; i++)
        {
            double t = i * 7.5 * Math.PI / 180, r2 = rad - (i % 6 == 0 ? 9 : 5);
            Add(Hair(cx + Math.Cos(t) * (rad - 2), cy + Math.Sin(t) * (rad - 2), cx + Math.Cos(t) * r2, cy + Math.Sin(t) * r2, i % 6 == 0 ? Ink3 : HairBrush));
        }
        Add(new Ellipse { Width = D, Height = D, Stroke = Accent, StrokeThickness = 3 }, cx - rad, cy - rad);
        // What the loupe shows, in two short lines inside the glass.
        var caption = new StackPanel();
        var count = new TextBlock { Text = StopsWord(_shown.Count(e => e.IsStop && e.Time.Date >= focusFrom)), FontSize = 14, FontWeight = FontWeights.SemiBold,
                                    Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center };
        caption.Children.Add(count);
        caption.Children.Add(new TextBlock { Text = Loc.T("last 30 days", "son 30 gün"), FontSize = 12, Foreground = Ink3, HorizontalAlignment = HorizontalAlignment.Center });
        caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Add(caption, cx - caption.DesiredSize.Width / 2, cy + rad * 0.40);

        int stops30 = _shown.Count(e => e.IsStop && e.Time.Date >= focusFrom);
        AutomationProperties.SetName(Scope, Loc.T($"Records from {_historyStart:d MMMM yyyy}; {stops30} stops in the last 30 days.",
                                                  $"Kayıt başlangıcı {_historyStart:d MMMM yyyy}; son 30 günde {stops30} kapanma."));
    }

    private void ShowReasons()
    {
        bool all = _technical || _allReasons || _notes.Count <= 3;
        var notes = _notes.Skip(1).ToList();
        all = all || notes.Count <= 3;
        Reasons.ItemsSource = (all ? notes : notes.Take(3)).Select(Reason.Of).ToList();
        MoreReasons.Visibility = _technical || notes.Count <= 3 ? Visibility.Collapsed : Visibility.Visible;
        MoreReasons.Content = _allReasons ? Loc.T("Show fewer", "Daha az göster") : Loc.T($"All reasons ({notes.Count})", $"Tüm gerekçeler ({notes.Count})");
    }

    private void OnMoreReasons(object sender, RoutedEventArgs e) { _allReasons = !_allReasons; ShowReasons(); }

    // ---- events ----

    private void ShowLists()
    {
        var stops = _shown.Where(e => e.IsStop).ToList();
        var warnings = _shown.Where(e => !e.IsStop).ToList();
        // One row per app or service, newest first: "fabrikamphoto.exe crashed 5 times" reads better than five rows.
        var apps = _apps.GroupBy(e => (e.Kind, Subject: e.Subject ?? ""))
                        .Select(g => g.OrderByDescending(e => e.Time).ToList())
                        .OrderByDescending(g => g[0].Time).ToList();
        FilterStops.Content = Loc.T($"Crashes  {stops.Count}", $"Çökmeler  {stops.Count}");
        FilterWarnings.Content = Loc.T($"Warnings  {warnings.Count}", $"Uyarılar  {warnings.Count}");
        FilterWarnings.ToolTip = Loc.T("Signs that did not stop the PC: corrected hardware errors, graphics resets, disk errors.",
                                       "Bilgisayarı durdurmayan işaretler: düzeltilen donanım hataları, ekran kartı sıfırlamaları, disk hataları.");
        FilterApps.Content = Loc.T($"Apps  {apps.Count}", $"Uygulamalar  {apps.Count}");
        FilterApps.ToolTip = Loc.T("Apps that crashed or stopped responding, and background services that stopped. They don't stop the PC.",
                                   "Çöken ya da yanıt vermeyen uygulamalar ve duran arka plan hizmetleri. Bilgisayarı durdurmazlar.");
        var rows = _filter switch
        {
            1 => warnings.Select(e => ToRow(e, _technical)).ToList(),
            2 => apps.Select(AppRow).ToList(),
            _ => stops.Select(e => ToRow(e, _technical)).ToList(),
        };
        EventsLede.Text = _filter switch
        {
            1 => Loc.T("Signs that did not stop the PC, newest first. Repeated ones are often early warnings.", "Bilgisayarı durdurmayan işaretler, en yenisi üstte. Tekrarlayanlar çoğu zaman erken uyarıdır."),
            2 => Loc.T("Apps that crashed or stopped responding, one row per app. They did not stop the PC.", "Çöken ya da yanıt vermeyen uygulamalar, her uygulama tek satırda. Bilgisayarı durdurmadılar."),
            _ => Loc.T("Every stop Windows recorded, newest first. Pick one to see what it means.", "Windows'un kaydettiği her kapanma, en yenisi üstte. Ne anlama geldiğini görmek için birini seç."),
        };
        Events.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _filter == 2
            ? Loc.T("No app crashed or stopped responding, and no service stopped.", "Çöken ya da yanıt vermeyen uygulama, duran hizmet yok.")
            : _shown.Count == 0
            ? Loc.T("Windows has no blue screens, sudden resets or hardware errors on record.", "Windows'ta kayıtlı mavi ekran, ani kapanma ya da donanım hatası yok.")
            : Loc.T("Nothing here.", "Burada bir şey yok.");
        DemoButton.Visibility = _shown.Count == 0 && !_demo ? Visibility.Visible : Visibility.Collapsed;
        if (!_narrowEvents && rows.Count > 0) Events.SelectedIndex = 0;
        else if (rows.Count == 0) DetailBox.Visibility = _narrowEvents ? Visibility.Collapsed : Visibility.Hidden;
    }

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        if (FilterWarnings is null || FilterApps is null || Events is null) return;
        _filter = FilterApps.IsChecked == true ? 2 : FilterWarnings.IsChecked == true ? 1 : 0;
        if (_current is not null) ShowLists();
    }

    /// <summary>One app or service: how many times, and (for a crash) the file it crashed in when that is not the app itself.</summary>
    private Row AppRow(List<CrashEvent> group)
    {
        var last = group[0];
        int n = group.Count;
        string times = last.Kind switch
        {
            CrashKind.AppCrash => Loc.T(n == 1 ? "Crashed once" : $"Crashed {n} times", n == 1 ? "Bir kez çöktü" : $"{n} kez çöktü"),
            CrashKind.AppHang => Loc.T(n == 1 ? "Stopped responding once" : $"Stopped responding {n} times", n == 1 ? "Bir kez yanıt vermedi" : $"{n} kez yanıt vermedi"),
            _ => Loc.T(n == 1 ? "Stopped once" : $"Stopped {n} times", n == 1 ? "Bir kez durdu" : $"{n} kez durdu"),
        };
        var modules = group.Select(ModuleOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string sub = modules.Count == 1 ? $"{times} · {modules[0]}" : times;
        string when = last.Time.Year == DateTime.Now.Year ? last.Time.ToString("dd MMM  HH:mm") : last.Time.ToString("dd MMM yyyy");
        return new Row(last, last.Subject ?? Loc.KindName(last.Kind), sub, when, last.Kind == CrashKind.AppCrash ? Amber : Muted, group);
    }

    /// <summary>The file an app crashed in, from "app.exe · module.dll · 0xc0000005"; null when it crashed in itself.</summary>
    private static string? ModuleOf(CrashEvent e) =>
        e.Kind == CrashKind.AppCrash && e.Detail?.Split(" · ") is { Length: 3 } p ? p[1] : null;

    /// <summary>Plain: what happened, in everyday words. Technical: the stop code, its hex value and the driver at fault.</summary>
    private Row ToRow(CrashEvent e, bool technical)
    {
        string sub;
        if (technical)
        {
            var parts = new List<string>();
            if (e.BugCheckCode is { } c) parts.Add($"{BugCheckCatalog.NameOf(c)} ({e.CodeText})");
            if (e.Dump?.Prime is { } p) parts.Add($"{p.Module.Name} · {Report.SourceName(p.Source)}");
            else if (e.Dump?.KernelOnly == true) parts.Add(Loc.T("no driver (Windows itself)", "sürücü yok (Windows'un kendisi)"));
            if (e.Whea is { } w) parts.Add(Report.WheaText(w));
            if (parts.Count == 0 && e.Detail is { } d) parts.Add(d);
            sub = string.Join("  ·  ", parts);
        }
        else
        {
            sub = e.BugCheckCode is { } c && BugCheckCatalog.Find(c) is { } info ? info.Meaning.TrimEnd('.')
                : e.Dump?.Prime is { } p ? Loc.T($"Points at {p.Module.Name}", $"{p.Module.Name} sürücüsünü gösteriyor")
                : e.Kind switch
                {
                    CrashKind.SuddenReset => Loc.T("Turned off with no warning", "Uyarısız kapandı"),
                    CrashKind.PowerButton => Loc.T("Power button held down", "Güç tuşuna basılı tutuldu"),
                    CrashKind.GpuReset => Loc.T("Screen may have gone black for a moment", "Ekran bir an kararmış olabilir"),
                    CrashKind.DiskError => Loc.T($"{Diagnosis.DiskOf(e.Detail)} could not read or write", $"{Diagnosis.DiskOf(e.Detail)} okuyamadı ya da yazamadı"),
                    CrashKind.HardwareError => e.IsStop ? Loc.T("The hardware stopped the PC", "Donanım bilgisayarı durdurdu") : Loc.T("Fixed by the hardware itself", "Donanım kendisi düzeltti"),
                    _ => "",
                };
        }
        string when = e.Time.Year == DateTime.Now.Year ? e.Time.ToString("dd MMM  HH:mm") : e.Time.ToString("dd MMM yyyy");
        Brush tint = e.Kind switch
        {
            CrashKind.BlueScreen => Red,
            CrashKind.SuddenReset or CrashKind.PowerButton => Amber,
            CrashKind.HardwareError when e.IsStop => Red,
            _ => Muted,
        };
        return new Row(e, Loc.KindName(e.Kind), sub, when, tint);
    }

    private async void OnSelectEvent(object sender, SelectionChangedEventArgs args)
    {
        if (Events.SelectedItem is not Row row) return;
        var e = row.Event;
        if (row.Group is { } group) { ShowAppDetail(row, group); return; }
        DTitle.Text = e.BugCheckCode is { } bc ? $"{row.Title} · {BugCheckCatalog.NameOf(bc)}" : row.Title;
        DWhen.Text = e.Time.ToString("dddd, d MMMM yyyy · HH:mm");

        var info = e.BugCheckCode is { } c ? BugCheckCatalog.Find(c) : null;
        DMeaning.Text = info?.Meaning ?? (e.Kind == CrashKind.BlueScreen
            ? Loc.T("A stop code this app does not describe yet. Search the code online.", "Bu uygulamanın henüz tanımadığı bir durdurma kodu. Kodu internette arat.")
            : Loc.KindMeaning(e.Kind));
        DAdvice.Text = info?.Advice ?? Loc.KindAdvice(e.Kind);
        DCause.Text = CauseText(e, null);
        DCauseLabel.Visibility = DCause.Visibility = DCause.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DAdviceLabel.Visibility = DAdvice.Visibility = DAdvice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DMeaningLabel.Visibility = DMeaning.Visibility = DMeaning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var tech = new List<string>();
        if (e.BugCheckCode is { } code)
        {
            tech.Add($"{Loc.T("Stop code", "Durdurma kodu"),-14}{e.CodeText}  {BugCheckCatalog.NameOf(code)}");
            var ps = e.Parameters ?? [];
            for (int i = 0; i < ps.Count; i++) tech.Add($"{"P" + (i + 1),-14}{ps[i]}");
        }
        if (e.Dump?.Prime is { } pm) tech.Add($"{Loc.T("Driver", "Sürücü"),-14}{pm.Module.Name}  [{Report.SourceName(pm.Source)}]");
        if (e.Whea is { } w) tech.Add($"{Loc.T("Hardware", "Donanım"),-14}{Report.WheaText(w)}");
        if (e.Detail is not null) tech.Add($"{Loc.T("Source", "Kaynak"),-14}{e.Detail}");
        if (e.DumpPath is not null) tech.Add($"{Loc.T("Dump", "Döküm"),-14}{e.DumpPath}");
        DTech.Text = string.Join("\n", tech);
        bool showTech = tech.Count > 0 && (_technical || e.BugCheckCode is not null);
        DTechLabel.Visibility = DTechBox.Visibility = showTech ? Visibility.Visible : Visibility.Collapsed;
        DDump.Tag = e.DumpPath;
        DDump.Visibility = e.DumpPath is not null && File.Exists(e.DumpPath) ? Visibility.Visible : Visibility.Collapsed;
        SetAction(e);

        DetailBox.Visibility = Visibility.Visible;
        DetailScroll.ScrollToTop();
        if (_narrowEvents) { ListBoxFrame.Visibility = Visibility.Collapsed; Back.Visibility = Visibility.Visible; }

        if (!_demo && e.Dump?.Prime is { } p)
        {
            var found = await Task.Run(() => DriverInfo.Find(p.Module.Name));
            if (Events.SelectedItem is Row now && now.Event == e) DCause.Text = CauseText(e, found);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        ListBoxFrame.Visibility = Visibility.Visible;
        DetailBox.Visibility = Visibility.Collapsed;
        Back.Visibility = Visibility.Collapsed;
        Events.SelectedIndex = -1;
    }

    private static string CauseText(CrashEvent e, DriverInfo? driver)
    {
        if (e.Dump is not { } d) return "";
        if (d.Prime is { } p)
        {
            string who = driver?.Company is { } c ? $"{p.Module.Name} ({c})" : p.Module.Name;
            string text = p.Source == EvidenceSource.BugCheckAddress
                ? Loc.T($"{who}: the crash happened inside this driver's code. Strong evidence.", $"{who}: çökme bu sürücünün kodunun içinde oldu. Güçlü kanıt.")
                : p.Source == EvidenceSource.InstructionPointer
                ? Loc.T($"{who}: the processor was inside this driver when Windows stopped. Weak evidence on its own.", $"{who}: Windows durduğunda işlemci bu sürücünün içindeydi. Tek başına zayıf kanıt.")
                : Loc.T($"{who}: this driver was running on the crashing thread. Moderate evidence: it may have been caught up in the crash rather than caused it.", $"{who}: bu sürücü çöken iş parçacığında çalışıyordu. Orta düzey kanıt: çökmeye yol açmamış, yalnızca ondan etkilenmiş de olabilir.");
            if (driver?.Devices is { Count: > 0 } devs)
                text += " " + Loc.T($"It drives: {string.Join(", ", devs.Take(3))}.", $"Çalıştırdığı cihaz: {string.Join(", ", devs.Take(3))}.");
            return text;
        }
        if (d.KernelOnly)
        {
            string text = Loc.T("No driver is implicated: the crash is inside Windows itself. That usually points at hardware (RAM, CPU, power) or a hang rather than a bad driver.",
                                "Hiçbir sürücü suçlanmıyor: çökme Windows'un kendi içinde. Bu genelde kötü bir sürücüden çok donanımı (RAM, işlemci, güç) ya da bir donmayı gösterir.");
            var leads = d.Leads.Take(2).Select(l => l.Module.Name).ToList();
            if (leads.Count > 0)
                text += " " + Loc.T($"Also on the crashing stack: {string.Join(", ", leads)} — a weak lead, worth noting if it repeats.", $"Çöken yığında ayrıca: {string.Join(", ", leads)} — zayıf bir ipucu, tekrar ederse önemli.");
            return text;
        }
        if (d.Suspects.Count == 0 && d.Modules.Count == 0)
            return Loc.T("Only the stop code could be read from this dump; Lupa can't read further into this kind of dump.", "Bu döküm dosyasından yalnız durdurma kodu okunabildi; Lupa bu tür dökümlerin ayrıntısını okuyamıyor.");
        return Loc.T("The dump was read, but it holds too little to name a driver.", "Döküm okundu ama bir sürücüyü işaret edecek kadar bilgi içermiyor.");
    }

    private void OnOpenDump(object sender, RoutedEventArgs args)
    {
        if (DDump.Tag is string path && File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    /// <summary>The one Windows page that helps with this event, opened by the detail's action button; none when nothing fits.</summary>
    private void SetAction(CrashEvent e)
    {
        (string Target, string Label, string Tip)? a =
            e.Dump?.Prime is not null || e.Kind == CrashKind.GpuReset || e.Whea?.Device is not null
                ? ("devmgmt.msc", Loc.T("Open Device Manager", "Aygıt Yöneticisi'ni aç"),
                   Loc.T("Find the device there › Properties › Driver › Roll Back Driver or Update Driver.", "Cihazı orada bul › Özellikler › Sürücü › Sürücüyü Geri Al ya da Sürücüyü Güncelleştir."))
            : e.Whea?.Part == HardwarePart.Memory || (e.Kind == CrashKind.BlueScreen && e.Dump?.KernelOnly == true)
                ? ("mdsched.exe", Loc.T("Test the memory", "Belleği test et"),
                   Loc.T("Windows Memory Diagnostic: it restarts the PC and tests the RAM before Windows starts. Save your work first.", "Windows Bellek Tanılama: bilgisayarı yeniden başlatır ve RAM'i Windows açılmadan test eder. Önce işini kaydet."))
            : e.Kind == CrashKind.DiskError
                ? ("diskmgmt.msc", Loc.T("Open Disk Management", "Disk Yönetimi'ni aç"),
                   Loc.T("See which drive this is and whether Windows still sees it.", "Bunun hangi disk olduğunu ve Windows'un onu hâlâ görüp görmediğini gör."))
            : e.Kind is CrashKind.SuddenReset or CrashKind.PowerButton
                ? ("ms-settings:powersleep", Loc.T("Open power settings", "Güç ayarlarını aç"),
                   Loc.T("Sleep and power settings; a PC that never sleeps rules out a sleep or wake problem.", "Uyku ve güç ayarları; hiç uyumayan bir bilgisayarda uyku ya da uyanma sorunu olasılığı ortadan kalkar."))
            : e.Kind is CrashKind.AppCrash or CrashKind.AppHang
                ? ("ms-settings:appsfeatures", Loc.T("Open installed apps", "Yüklü uygulamaları aç"),
                   Loc.T("Find the app there › Advanced options › Repair or Reset, or uninstall it.", "Uygulamayı orada bul › Gelişmiş seçenekler › Onar ya da Sıfırla; ya da kaldır."))
            : e.Kind == CrashKind.ServiceCrash
                ? ("services.msc", Loc.T("Open Services", "Hizmetler'i aç"),
                   Loc.T("Find the service there to see which program it belongs to.", "Hizmeti orada bulup hangi programa ait olduğunu gör."))
            : null;
        DAction.Visibility = a is null ? Visibility.Collapsed : Visibility.Visible;
        if (a is { } x) { DAction.Tag = x.Target; DAction.Content = x.Label; DAction.ToolTip = x.Tip; }
    }

    private void OnAction(object sender, RoutedEventArgs args)
    {
        if (DAction.Tag is not string target) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Win32Exception e) { Log.Write($"{target} did not open: " + e.Message); }
    }

    /// <summary>What the detail shows, as plain text for an email or a support ticket. No user or PC name is in it.</summary>
    private void OnCopy(object sender, RoutedEventArgs args)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(DTitle.Text).AppendLine(DWhen.Text);
        foreach (var (label, body) in new[] { (DCauseLabel, DCause), (DMeaningLabel, DMeaning), (DAdviceLabel, DAdvice) })
            if (body.Visibility == Visibility.Visible && body.Text.Length > 0) sb.AppendLine().AppendLine(label.Text).AppendLine(body.Text);
        if (DTechBox.Visibility == Visibility.Visible && DTech.Text.Length > 0) sb.AppendLine().AppendLine(DTechLabel.Text).AppendLine(DTech.Text);
        sb.AppendLine().Append($"— Lupa {AutoUpdate.Current.ToString(3)}");
        string text = Report.Scrub(sb.ToString(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
        try
        {
            Clipboard.SetText(text);
            DCopy.Content = Loc.T("Copied", "Kopyalandı");
            var reset = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            reset.Tick += (_, _) => { reset.Stop(); DCopy.Content = Loc.T("Copy details", "Ayrıntıları kopyala"); };
            reset.Start();
        }
        catch (System.Runtime.InteropServices.COMException e) { Log.Write("Clipboard busy: " + e.Message); }
    }

    /// <summary>One app or service: what happened, how often, which files it crashed in, and what to do.</summary>
    private void ShowAppDetail(Row row, IReadOnlyList<CrashEvent> group)
    {
        var last = group[0];
        DTitle.Text = $"{Loc.KindName(last.Kind)} · {row.Title}";
        var first = group[^1];
        DWhen.Text = group.Count == 1
            ? last.Time.ToString("dddd, d MMMM yyyy · HH:mm")
            : Loc.T($"{group.Count} times · first {first.Time:d MMMM} · last {last.Time:d MMMM, HH:mm}", $"{group.Count} kez · ilk {first.Time:d MMMM} · son {last.Time:d MMMM, HH:mm}");
        DCause.Text = "";
        var modules = group.Select(ModuleOf).OfType<string>().GroupBy(m => m, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
        if (modules.Count > 0)
        {
            var top = modules[0];
            DCause.Text = top.Count() == group.Count
                ? Loc.T($"Every time inside {top.Key}. A file the app loads, not the app itself, is the usual suspect: a plug-in, an add-on or a component that came with it.",
                        $"Her seferinde {top.Key} içinde. Genelde suçlu uygulamanın kendisi değil, yüklediği bir dosyadır: bir eklenti ya da onunla gelen bir bileşen.")
                : Loc.T($"Most often inside {top.Key} ({top.Count()} of {group.Count}).", $"Çoğunlukla {top.Key} içinde ({group.Count} kezin {top.Count()} tanesinde).");
        }
        DMeaning.Text = Loc.KindMeaning(last.Kind);
        DAdvice.Text = Loc.KindAdvice(last.Kind);
        DCauseLabel.Visibility = DCause.Visibility = DCause.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DMeaningLabel.Visibility = DMeaning.Visibility = Visibility.Visible;
        DAdviceLabel.Visibility = DAdvice.Visibility = Visibility.Visible;

        DTech.Text = string.Join("\n", group.Take(12).Select(e => $"{e.Time:yyyy-MM-dd HH:mm}  {e.Detail}"))
                     + (group.Count > 12 ? "\n" + Loc.T($"… {group.Count - 12} more", $"… {group.Count - 12} tane daha") : "");
        DTechLabel.Visibility = DTechBox.Visibility = Visibility.Visible;
        DDump.Visibility = Visibility.Collapsed;
        SetAction(last);

        DetailBox.Visibility = Visibility.Visible;
        DetailScroll.ScrollToTop();
        if (_narrowEvents) { ListBoxFrame.Visibility = Visibility.Collapsed; Back.Visibility = Visibility.Visible; }
    }

    // ---- hardware and changes ----

    private void ShowHardware(IReadOnlyList<CrashEvent> events, DateTime now, IReadOnlyList<MemoryTest> tests)
    {
        var recent = events.Where(e => e.Time >= now.AddDays(-Summary.RecentDays)).ToList();
        var whea = recent.Where(e => e.Kind == CrashKind.HardwareError).ToList();
        string clean = Loc.T("clean", "temiz");
        HwRow Part(string glyph, string name, List<CrashEvent> hits, string ok, Func<List<CrashEvent>, string> bad)
        {
            bool fatal = hits.Any(h => h.IsStop);
            return hits.Count == 0
                ? new HwRow(glyph, name, clean, Green, ok)
                : new HwRow(glyph, name, Loc.T($"{hits.Count} event(s)", $"{hits.Count} olay"), fatal ? Red : Amber, bad(hits));
        }
        var cpu = whea.Where(e => e.Whea?.Part == HardwarePart.Cpu).ToList();
        var mem = whea.Where(e => e.Whea?.Part == HardwarePart.Memory).ToList();
        var pcie = whea.Where(e => e.Whea?.Part is HardwarePart.Pcie or HardwarePart.Unknown).ToList();
        var gpu = recent.Where(e => e.Kind == CrashKind.GpuReset).ToList();
        var disk = recent.Where(e => e.Kind == CrashKind.DiskError).ToList();
        var lastTest = tests.OrderByDescending(t => t.Time).FirstOrDefault();

        var rows = new List<HwRow>
        {
            Part("", Loc.T("Processor", "İşlemci"), cpu, Loc.T("The processor reported no errors.", "İşlemci hata bildirmedi."),
                h => Diagnosis.HardwareNotes(h).Skip(1).FirstOrDefault() ?? Loc.T("The CPU reported errors.", "İşlemci hata bildirdi.")),
            Part("", Loc.T("Memory (RAM)", "Bellek (RAM)"), mem,
                lastTest is null ? Loc.T("No memory errors reported. Windows Memory Diagnostic has not run recently.", "Bellek hatası bildirilmedi. Windows Bellek Tanılama yakın zamanda çalışmadı.")
                : lastTest.Passed ? Loc.T($"No memory errors reported. Windows Memory Diagnostic passed on {lastTest.Time:d MMM}.", $"Bellek hatası bildirilmedi. Windows Bellek Tanılama {lastTest.Time:d MMM} tarihinde hata bulmadı.")
                : Loc.T($"Windows Memory Diagnostic found errors on {lastTest.Time:d MMM}.", $"Windows Bellek Tanılama {lastTest.Time:d MMM} tarihinde hata buldu."),
                h => Loc.T($"{h.Count} memory error(s) were corrected. Test the RAM without EXPO/XMP.", $"{h.Count} bellek hatası düzeltildi. RAM'i EXPO/XMP kapalıyken test et.")),
            Part("", Loc.T("PCIe devices", "PCIe cihazları"), pcie, Loc.T("No bus errors.", "Veri yolu hatası yok."),
                h => string.Join(", ", h.Select(e => e.Whea?.Device).OfType<string>().Distinct().Take(3).DefaultIfEmpty(Loc.T("A device reported errors.", "Bir cihaz hata bildirdi.")))),
            Part("", Loc.T("Graphics", "Ekran kartı"), gpu, Loc.T("The graphics driver never had to be reset.", "Ekran kartı sürücüsü hiç sıfırlanmadı."),
                h => Loc.T("The graphics driver stopped responding and Windows reset it. Reinstall it cleanly; remove any GPU overclock.", "Ekran kartı sürücüsü yanıt vermeyi kesti ve Windows onu sıfırladı. Sürücüyü temiz kur; ekran kartı hız aşırtmasını kaldır.")),
            Part("", Loc.T("Disks", "Diskler"), disk, Loc.T("No read or write errors.", "Okuma ya da yazma hatası yok."),
                h => Diagnosis.Explain(h, now).Skip(1).FirstOrDefault(n => n.Contains("disk", StringComparison.OrdinalIgnoreCase)) ?? Loc.T("A disk reported errors.", "Bir disk hata bildirdi.")),
        };
        if (lastTest is { Passed: false } && rows[1].State == clean)
            rows[1] = rows[1] with { State = Loc.T("test found errors", "test hata buldu"), Tint = Red };
        HardwareList.ItemsSource = rows;
    }

    private void ShowChanges(IReadOnlyList<ChangeEvent> changes, RateShift? shift)
    {
        var linked = new Dictionary<ChangeEvent, ChangeSuspect>();
        foreach (var s in _linked) foreach (var c in s.Changes) linked.TryAdd(c, s);
        // Crashes in the two weeks before and after each change: the raw figures behind the flag.
        var stopTimes = _shown.Where(e => e.Kind is CrashKind.BlueScreen or CrashKind.SuddenReset).Select(e => e.Time).ToList();
        (int B, int A) Around(DateTime t) => (stopTimes.Count(x => x >= t.AddDays(-ChangeCorrelation.WindowDays) && x < t),
                                              stopTimes.Count(x => x > t && x <= t.AddDays(ChangeCorrelation.WindowDays)));
        ColWhen.Text = Loc.T("Date", "Tarih");
        ColKind.Text = Loc.T("Kind", "Tür");
        ColName.Text = Loc.T("What was installed", "Ne kuruldu");
        ColAround.Text = Loc.T("Crashes (2 weeks before → after)", "Çökme (2 hafta önce → sonra)");
        ChangesList.ItemsSource = changes.OrderByDescending(c => c.Time).Select(c => new ChangeRow(
            c.Time.ToString("dd MMM yyyy"),
            c.Kind switch { ChangeKind.Driver => Loc.T("Driver", "Sürücü"), ChangeKind.App => Loc.T("App", "Uygulama"), _ => Loc.T("Update", "Güncelleme") },
            c.Name,
            linked.TryGetValue(c, out var s)
                ? Loc.T($"Crashes {s.RateRatio:0.#}× more frequent after this ({s.Before} → {s.After} in two weeks)", $"Bundan sonra çökmeler {s.RateRatio:0.#} kat sıklaştı (iki haftada {s.Before} → {s.After})")
                : "",
            $"{Around(c.Time).B,2} → {Around(c.Time).A,-2}",
            Loc.T("Blue screens and sudden resets in the 14 days before and after.", "Öncesindeki ve sonrasındaki 14 günde mavi ekran ve ani kapanmalar."))).ToList();
        var finding = Diagnosis.ChangeNotes(_linked).Concat(Diagnosis.ShiftNotes(shift)).FirstOrDefault();
        ChangesFinding.Visibility = finding is null ? Visibility.Collapsed : Visibility.Visible;
        ChangesFindingText.Text = finding ?? "";
    }

    // ---- mode, options ----

    private void OnMode(object sender, RoutedEventArgs e)
    {
        if (ModeTech is null || ModePlain is null || _technical == (ModeTech.IsChecked == true)) return;
        _technical = ModeTech.IsChecked == true;
        if (_noSave) { if (_current is not null) Render(_current); return; }
        var store = SeenStore.Load(SeenStore.DefaultPath);
        store.Technical = _technical;
        try { store.Save(SeenStore.DefaultPath); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        if (_current is not null) Render(_current);
    }

    private void OnExport(object sender, RoutedEventArgs args)
    {
        if (_verdict is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"Lupa-{(_demo ? "example" : "report")}-{DateTime.Now:yyyy-MM-dd}.txt",
            Filter = Loc.T("Text file", "Metin dosyası") + " (*.txt)|*.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) != true) return;
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        var text = Report.Build(new Report.Input(_shown, _notes, _verdict, _historyStart, DateTime.Now, version, Environment.OSVersion.Version.ToString(), _apps),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
        try
        {
            File.WriteAllText(dialog.FileName, text);
            Process.Start("explorer.exe", $"/select,\"{dialog.FileName}\"");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write("Report not saved: " + e.Message);
            MessageBox.Show(this, Loc.T("The report could not be saved there. Try another folder.", "Rapor oraya kaydedilemedi. Başka bir klasör dene."), "Lupa");
        }
    }

    private void OnDemo(object sender, RoutedEventArgs args) => ShowDemo();

    private bool _noSave;

    /// <summary>Screenshots: Simple or Technical wording without touching the saved choice.</summary>
    public void UseWording(bool technical)
    {
        _noSave = true;
        (technical ? ModeTech : ModePlain).IsChecked = true;
    }

    public void ShowDemo()
    {
        _demo = true;
        var (events, changes, start, tests) = DemoData.Build(DateTime.Now);
        Render(new Snapshot(events, changes, start, tests, DemoData.Apps(DateTime.Now)));
        Nav.SelectedIndex = 0;
    }

    private void OnDemoBack(object sender, RoutedEventArgs args)
    {
        _demo = false;
        if (_real is not null) Render(_real);
    }

    // ---- brand ----

    /// <summary>
    /// The interface takes its colours from the icon: controls use the loupe's ivory on dark and the plate's deep
    /// petrol on light, and links use the plate's teal. The amber of the crack stays in the icon, because amber
    /// already means "warning" in the lists, and red keeps meaning "crash". Light or dark itself follows Windows.
    /// </summary>
    private void ApplyBrand()
    {
        var text = (TryFindResource("TextFillColorPrimaryBrush") as SolidColorBrush)?.Color ?? Colors.White;
        bool dark = (0.2126 * text.R + 0.7152 * text.G + 0.0722 * text.B) / 255 > 0.5;
        void Set(string key, uint argb) => Resources[key] = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        if (dark)
        {
            Set("AccentFillColorDefaultBrush", 0xFFEFE9DD);   // the loupe's ivory
            Set("AccentFillColorSecondaryBrush", 0xFFF6F1E7);
            Set("AccentFillColorTertiaryBrush", 0xFFDDD6C8);
            Set("AccentTextFillColorPrimaryBrush", 0xFF8ED2C7); // the plate's teal, lifted for dark
            Set("TextOnAccentFillColorPrimaryBrush", 0xFF0D3034); // deep petrol on ivory
        }
        else
        {
            Set("AccentFillColorDefaultBrush", 0xFF1D5A5B);   // the plate's deep petrol
            Set("AccentFillColorSecondaryBrush", 0xFF256868);
            Set("AccentFillColorTertiaryBrush", 0xFF2F7575);
            Set("AccentTextFillColorPrimaryBrush", 0xFF16605E); // petrol, dark enough for text on white
            Set("TextOnAccentFillColorPrimaryBrush", 0xFFF6F1E7); // ivory on petrol
        }
    }

    // ---- settings ----

    private void LabelSettings()
    {
        SettingsTitle.Text = Loc.T("Settings", "Ayarlar");
        SettingsLede.Text = Loc.T("Lupa works on this PC only and sends nothing anywhere.", "Lupa yalnızca bu bilgisayarda çalışır ve hiçbir yere bir şey göndermez.");
        SecStart.Text = Loc.T("Startup and notifications", "Başlangıç ve bildirimler");
        SetAutostartTitle.Text = Loc.T("Start with Windows", "Windows ile başlat");
        SetAutostartText.Text = Loc.T("Lupa waits quietly in the notification area, so it sees the next crash as soon as the PC is back.", "Lupa bildirim alanında sessizce bekler; böylece bilgisayar açılır açılmaz bir sonraki çökmeyi görür.");
        SetNotifyTitle.Text = Loc.T("Notify me after a crash", "Çökmeden sonra bildir");
        SetNotifyText.Text = Loc.T("A notification after a blue screen, sudden reset or graphics reset. Warnings that did not stop the PC stay in the window.", "Mavi ekran, ani kapanma ya da ekran kartı sıfırlamasından sonra bildirim. Bilgisayarı durdurmayan uyarılar pencerede kalır.");
        SecReport.Text = Loc.T("Report and example", "Rapor ve örnek");
        SetExportTitle.Text = Loc.T("Save a report", "Rapor kaydet");
        SetExportText.Text = Loc.T("A text file for a forum or a repair shop. Your user name, PC name and profile folder are left out.", "Forum ya da teknik servis için metin dosyası. Kullanıcı adın, bilgisayar adın ve profil klasörün yazılmaz.");
        SetExport.Content = Loc.T("Save…", "Kaydet…");
        SetDemoTitle.Text = Loc.T("Example data", "Örnek veri");
        SetDemoText.Text = Loc.T("See how Lupa explains a PC with a faulty driver. Your own records are not touched.", "Lupa'nın hatalı sürücüsü olan bir bilgisayarı nasıl açıkladığını gör. Kendi kayıtlarına dokunulmaz.");
        SecDumps.Text = Loc.T("Crash dumps", "Döküm dosyaları");
        SetUnlockTitle.Text = Loc.T("Locked crash dumps", "Kilitli döküm dosyaları");
        SetUnlock.Content = Loc.T("Read (admin)…", "Oku (yönetici)…");
        SetDumpFolderTitle.Text = Loc.T("Dump folder", "Döküm klasörü");
        SetDumpFolderText.Text = Loc.T("The folder where Windows keeps small crash dumps; Lupa reads them from here.", "Windows'un küçük döküm dosyalarını tuttuğu klasör; Lupa onları buradan okur.");
        SetDumpFolder.Content = Loc.T("Open", "Aç");
        SecUpdates.Text = Loc.T("Updates", "Güncellemeler");
        SetUpdatesTitle.Text = Loc.T("Tell me when a new version is out", "Yeni sürüm çıkınca haber ver");
        SetCheck.Content = Loc.T("Check for updates", "Güncellemeleri denetle");
        UpdateNow.Content = Loc.T("Update now", "Şimdi güncelle");
        SecData.Text = Loc.T("Data and privacy", "Veri ve gizlilik");
        SetDataTitle.Text = Loc.T("What Lupa keeps", "Lupa neyi saklar");
        SetDataText.Text = Loc.T("One settings file (crashes already shown, your choices, fixes you tried) and a small log of its own errors.", "Tek bir ayar dosyası (gösterilen çökmeler, seçimlerin, denediğin çözümler) ve kendi hatalarının küçük bir günlüğü.");
        SetOpenData.Content = Loc.T("Settings file", "Ayar dosyası");
        SetOpenLog.Content = Loc.T("Error log", "Hata günlüğü");
        SetResetTitle.Text = Loc.T("Start fresh", "Sıfırdan başla");
        SetResetText.Text = Loc.T("Forgets the crashes already shown and the fixes you tried. The Windows records stay as they are.", "Gösterilen çökmeleri ve denediğin çözümleri unutur. Windows kayıtları olduğu gibi kalır.");
        SetReset.Content = Loc.T("Reset…", "Sıfırla…");
        SecAbout.Text = Loc.T("About", "Hakkında");
        SecFamily.Text = Loc.T("Also by Malthen", "Malthen'in diğer uygulamaları");
        SetPrivacy.Content = Loc.T("Privacy policy", "Gizlilik politikası");
    }

    private async void LoadSettings()
    {
        FamilyList.ItemsSource = Family();
        var store = SeenStore.Load(SeenStore.DefaultPath);
        SetNotify.IsChecked = store.Notifications;
        SetDemo.Content = _demo ? Loc.T("Back to my PC", "Bilgisayarıma dön") : Loc.T("Show", "Göster");

        int locked = EventSource.LockedDumps;
        SetUnlockRow.Visibility = Autostart.IsPackaged ? Visibility.Collapsed : Visibility.Visible;
        SetUnlock.IsEnabled = locked > 0;
        SetUnlockText.Text = locked > 0
            ? Loc.T($"Windows lets only administrators open {locked} newer dump(s). After one UAC prompt Lupa copies them to your own AppData folder and reads them there.",
                    $"Windows {locked} yeni döküm dosyasını yalnızca yöneticilere açıyor. Tek bir UAC onayından sonra Lupa onları senin AppData klasörüne kopyalayıp orada okur.")
            : Loc.T("Every dump on this PC can be read; nothing is locked.", "Bu bilgisayardaki tüm döküm dosyaları okunabiliyor; kilitli olan yok.");

        SetUpdates.IsEnabled = SetCheck.IsEnabled = AutoUpdate.Applies;
        SetUpdates.IsChecked = AutoUpdate.Applies && AutoUpdate.IsEnabled;
        string version = AutoUpdate.Current.ToString(3);
        SetUpdatesText.Text = Loc.T("Checks at most once a day. Nothing is installed until you choose “Update now”.", "Günde en fazla bir kez bakar. Sen “Şimdi güncelle” demeden hiçbir şey kurulmaz.");
        SetCheckTitle.Text = Loc.T($"Lupa {version}", $"Lupa {version}");
        if (_checkStatus is null)
            SetCheckText.Text = AutoUpdate.Applies
                ? Loc.T("Updates come from the official Lupa releases on GitHub and install only if the file checks out.", "Güncellemeler GitHub'daki resmi Lupa sürümlerinden gelir; yalnızca dosya doğrulanırsa kurulur.")
                : Loc.T("The Microsoft Store keeps Lupa up to date.", "Lupa'yı Microsoft Store güncel tutar.");
        SetAboutTitle.Text = $"Lupa {version}";
        string copyright = typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyCopyrightAttribute), false)
            .OfType<System.Reflection.AssemblyCopyrightAttribute>().FirstOrDefault()?.Copyright ?? "© Malthen";
        SetAboutText.Text = Loc.T("Explains why a Windows PC crashed, in plain words.", "Bir Windows bilgisayarının neden çöktüğünü sade bir dille anlatır.") + "\n" + copyright;
        SetAutostart.IsChecked = await Autostart.IsOnAsync();
    }

    private async void OnSetAutostart(object sender, RoutedEventArgs e) => SetAutostart.IsChecked = await Autostart.SetAsync(SetAutostart.IsChecked == true);

    private void OnSetNotify(object sender, RoutedEventArgs e)
    {
        var store = SeenStore.Load(SeenStore.DefaultPath);
        store.Notifications = SetNotify.IsChecked == true;
        try { store.Save(SeenStore.DefaultPath); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write("Setting not saved: " + x.Message); }
    }

    private void OnSetUpdates(object sender, RoutedEventArgs e) => AutoUpdate.IsEnabled = SetUpdates.IsChecked == true;

    private string? _checkStatus;
    private AutoUpdate.Release? _offered;

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        SetCheck.IsEnabled = false;
        SetCheckText.Text = _checkStatus = Loc.T("Checking…", "Denetleniyor…");
        try
        {
            var rel = await AutoUpdate.LatestAsync();
            if (rel is not null && rel.Version > AutoUpdate.Trim(AutoUpdate.Current))
            {
                SetCheckText.Text = _checkStatus = Loc.T($"Lupa {rel.Version} is available.", $"Lupa {rel.Version} çıktı.");
                OfferUpdate(rel);
            }
            else SetCheckText.Text = _checkStatus = Loc.T("You have the latest version.", "En son sürümü kullanıyorsun.");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            SetCheckText.Text = _checkStatus = Loc.T("Could not reach GitHub. Check the connection and try again.", "GitHub'a ulaşılamadı. Bağlantını kontrol edip yeniden dene.");
            Log.Write("Manual update check failed: " + ex.Message);
        }
        finally { SetCheck.IsEnabled = true; }
    }

    /// <summary>A newer version: say so on the summary and let the user decide.</summary>
    private void OfferUpdate(AutoUpdate.Release rel)
    {
        _offered = rel;
        bool checkable = rel.SetupUrl is not null && rel.Sha256 is not null;
        UpdateText.Text = checkable
            ? Loc.T($"Lupa {rel.Version} is available. Updating takes a minute; Lupa opens again by itself.", $"Lupa {rel.Version} çıktı. Güncelleme bir dakika sürer; Lupa kendiliğinden yeniden açılır.")
            : Loc.T($"Lupa {rel.Version} is available.", $"Lupa {rel.Version} çıktı.");
        UpdateNow.Content = checkable ? Loc.T("Update now", "Şimdi güncelle") : Loc.T("Open download page", "İndirme sayfasını aç");
        UpdateNow.IsEnabled = true;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private async void OnUpdateNow(object sender, RoutedEventArgs e)
    {
        if (_offered is not { } rel) return;
        if (rel.SetupUrl is null || rel.Sha256 is null) { Open(rel.PageUrl); return; }
        UpdateNow.IsEnabled = false;
        UpdateText.Text = Loc.T("Downloading the update…", "Güncelleme indiriliyor…");
        try
        {
            var progress = new Progress<double>(f => UpdateText.Text = Loc.T($"Downloading the update… {f:P0}", $"Güncelleme indiriliyor… %{f * 100:0}"));
            if (await AutoUpdate.InstallAsync(rel, progress))
            {
                AllowClose = true;
                Application.Current.Shutdown();
                return;
            }
            UpdateText.Text = Loc.T("The download didn't match the published file, so it wasn't run. You can get the update from the download page.",
                                    "İndirilen dosya yayımlanan dosyayla eşleşmedi, bu yüzden çalıştırılmadı. Güncellemeyi indirme sayfasından alabilirsin.");
            UpdateNow.Content = Loc.T("Open download page", "İndirme sayfasını aç");
            _offered = rel with { SetupUrl = null };
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            UpdateText.Text = Loc.T("The update couldn't be downloaded: ", "Güncelleme indirilemedi: ") + ex.Message;
        }
        UpdateNow.IsEnabled = true;
    }

    private void OnSetDemo(object sender, RoutedEventArgs e)
    {
        if (_demo) OnDemoBack(sender, e); else ShowDemo();
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { Log.Write($"Could not open {target}: {e.Message}"); }
    }

    private void OnDumpFolder(object sender, RoutedEventArgs e) => Open(EventSource.DumpFolders().First());

    private void OnOpenData(object sender, RoutedEventArgs e)
    {
        if (File.Exists(SeenStore.DefaultPath)) Process.Start("explorer.exe", $"/select,\"{SeenStore.DefaultPath}\"");
        else Open(System.IO.Path.GetDirectoryName(SeenStore.DefaultPath)!);
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        var log = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lupa", "log.txt");
        if (File.Exists(log)) Open(log);
        else MessageBox.Show(this, Loc.T("No errors so far: the log is empty.", "Şimdiye kadar hata yok: günlük boş."), "Lupa");
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Loc.T("Forget the crashes already shown and the fixes you tried?", "Gösterilen çökmeler ve denediğin çözümler unutulsun mu?"), "Lupa",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var store = SeenStore.Load(SeenStore.DefaultPath);
        store.Seen.Clear();
        store.Attempts.Clear();
        store.FirstRunDone = false;
        try { store.Save(SeenStore.DefaultPath); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write("Reset not saved: " + x.Message); }
        ShowAttempt();
    }

    private void OnPrivacy(object sender, RoutedEventArgs e) => Open("https://malthen.dev/privacy/lupa");

    /// <summary>A sister app: opened if it is installed, otherwise its page on malthen.dev. No ads, no nagging: it lives in Settings only.</summary>
    private sealed record FamilyApp(string Name, string Text, string Action, string Target);

    private static IReadOnlyList<FamilyApp> Family()
    {
        string programs = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        FamilyApp App(string name, string text, string exe, string slug)
        {
            string path = System.IO.Path.Combine(programs, name, exe);
            return File.Exists(path)
                ? new(name, text, Loc.T("Open", "Aç"), path)
                : new(name, text, Loc.T("Learn more", "Göz at"), $"https://malthen.dev/ProjectDetail/{slug}");
        }
        return
        [
            App("Kestrel", Loc.T("Shows what starts with Windows and what slows it down, and cleans up safely. Handy when crashes come with a slow, cluttered PC.",
                                 "Windows ile neyin açıldığını ve neyin yavaşlattığını gösterir, güvenle temizler. Çökmelere yavaş ve dağınık bir bilgisayar eşlik ediyorsa işe yarar."), "Kestrel.exe", "kestrel"),
            App("Dusk", Loc.T("A calm shutdown timer: turn the PC off after a download or at a set time, without leaving it running all night.",
                              "Sakin bir kapatma zamanlayıcısı: bilgisayarı bir indirme bitince ya da belirli bir saatte kapatır, bütün gece açık kalmaz."), "Dusk.exe", "dusk"),
        ];
    }

    private void OnFamily(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FamilyApp app }) Open(app.Target);
    }


    // ---- layout ----

    /// <summary>Rail collapses to icons, panels stack, and an event opens over the list as the window narrows.</summary>
    private void OnWindowSize(object sender, SizeChangedEventArgs e)
    {
        // Big windows: scale everything together (text, spacing, the 1200 px column) up to 1.3×, so nothing ends up small.
        double scale = Math.Clamp(e.NewSize.Width / 1500.0, 1.0, 1.3);
        Zoom.ScaleX = Zoom.ScaleY = scale;
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome) chrome.CaptionHeight = 44 * scale;
        double w = e.NewSize.Width / scale;
        bool collapse = w < 900;
        if (collapse != _railCollapsed)
        {
            _railCollapsed = collapse;
            RailColumn.Width = new GridLength(collapse ? 64 : 232);
            ModeLabel.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
            Status.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
            
            ((FrameworkElement)ModePlain.Parent).Parent.SetValue(VisibilityProperty, collapse ? Visibility.Collapsed : Visibility.Visible);
            BuildNav();
        }
        double content = w - (collapse ? 64 : 232) - 64;

        // The finding and the evidence split sit side by side, or one under the other when the column is narrow.
        bool stack = content < 760;
        FindingGap.Width = new GridLength(stack ? 0 : 48);
        FindingRight.Width = stack ? new GridLength(0) : new GridLength(7, GridUnitType.Star);
        Grid.SetRow(WhyBox, stack ? 1 : 0);
        Grid.SetColumn(WhyBox, stack ? 0 : 2);
        WhyBox.Margin = new Thickness(0, stack ? 32 : 0, 0, 0);

        bool narrow = content < 820;
        if (narrow != _narrowEvents)
        {
            _narrowEvents = narrow;
            DetailGap.Width = new GridLength(narrow ? 0 : 16);
            ListCol.Width = new GridLength(narrow ? 1 : 5, GridUnitType.Star);
            DetailCol.Width = narrow ? new GridLength(0) : new GridLength(6, GridUnitType.Star);
            Grid.SetColumn(DetailBox, narrow ? 0 : 2);
            ListBoxFrame.Visibility = Visibility.Visible;
            Back.Visibility = Visibility.Collapsed;
            DetailBox.Visibility = narrow ? Visibility.Collapsed : (Events.SelectedItem is null ? Visibility.Hidden : Visibility.Visible);
        }
    }

    /// <summary>Renders the whole window, as it is on screen, to a PNG (for Store screenshots of the example data).</summary>
    public void SaveShot(string file)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var content = (FrameworkElement)Content;
        // The content is drawn with its layout scale (big windows zoom up to 1.3x), so the picture is that much bigger.
        double w = content.ActualWidth * Zoom.ScaleX, h = content.ActualHeight * Zoom.ScaleY;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(R("SolidBackgroundFillColorBaseBrush", Colors.Black), null, new Rect(0, 0, w, h));
        bmp.Render(bg);
        bmp.Render(content);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(file);
        png.Save(f);
    }

    /// <summary>Captures the window as the screen shows it, title bar and caption buttons included.</summary>
    public void SaveScreen(string file)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int x = (int)(Left * dpi.DpiScaleX), y = (int)(Top * dpi.DpiScaleY), w = (int)(ActualWidth * dpi.DpiScaleX), h = (int)(ActualHeight * dpi.DpiScaleY);
        using var bmp = new System.Drawing.Bitmap(w, h);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>Opens a page by number (0 Summary, 1 Events, 2 Hardware, 3 Changes); used for screenshots.</summary>
    /// <summary>Picks the Events list (0 crashes, 1 warnings, 2 apps); used for screenshots.</summary>
    public void ShowFilter(int i) => (i switch { 1 => FilterWarnings, 2 => FilterApps, _ => FilterStops }).IsChecked = true;

    public void ShowPage(int i) { if (i == 4) NavSettings.SelectedIndex = 0; else Nav.SelectedIndex = i; }

    private async void OnUnlock(object sender, RoutedEventArgs args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--copy-dumps") { UseShellExecute = true, Verb = "runas" });
            if (p is not null) await p.WaitForExitAsync();
        }
        catch (Win32Exception) { return; } // the user said no to the UAC prompt
        OnRefresh(sender, args);
    }

    private async void OnRefresh(object sender, RoutedEventArgs args)
    {
        if (_demo) return;
        RefreshButton.IsEnabled = false;
        try { ShowSnapshot(await Task.Run(Snapshot.Read)); }
        finally { RefreshButton.IsEnabled = true; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps watching from the tray; Quit is in the tray menu.
        if (!AllowClose) { e.Cancel = true; Hide(); HiddenToTray?.Invoke(); }
        base.OnClosing(e);
    }

}
