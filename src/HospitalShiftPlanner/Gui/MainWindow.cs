using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Solver;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner.Gui;

/// <summary>
/// Hlavní nativní desktopové okno aplikace se 4 záložkami (Avalonia UI).
/// </summary>
public class MainWindow : Window
{
    private static readonly (string Prefix, string Label)[] ScenarioOrder =
    {
        ("vo1", "VO1 - Jednoduché plánování"),
        ("vt2", "VT2 - Individuální dostupnost lékařů"),
        ("vu3", "VU3 - Kvalifikace a vztahy mezi lékaři"),
        ("o4v", "O4V - Změny v průběhu plánovaného období"),
        ("r5x", "R5X - Nedostatek personálu"),
    };

    private static readonly Dictionary<string, string> EngineStateLabels = new()
    {
        ["IDLE"] = "Připraveno (IDLE)",
        ["RUNNING"] = "Probíhá výpočet (RUNNING)",
        ["PAUSED"] = "Pozastaveno (PAUSED)",
        ["FINISHED"] = "Dokončeno (FINISHED)",
        ["TIMEOUT"] = "Vypršel čas (TIMEOUT)",
        ["STOPPED"] = "Zastaveno (STOPPED)",
        ["ERROR"] = "Chyba (ERROR)",
    };

    private static readonly IBrush BrushPrimary = SolidColorBrush.Parse("#0F4C81");
    private static readonly IBrush BrushSurface = SolidColorBrush.Parse("#FFFFFF");
    private static readonly IBrush BrushBorder = SolidColorBrush.Parse("#CBD5E1");
    private static readonly IBrush BrushBg = SolidColorBrush.Parse("#F1F5F9");
    private static readonly IBrush BrushAvailBg = SolidColorBrush.Parse("#DCFCE7");
    private static readonly IBrush BrushAvailFg = SolidColorBrush.Parse("#166534");
    private static readonly IBrush BrushUnavailBg = SolidColorBrush.Parse("#FEE2E2");
    private static readonly IBrush BrushUnavailFg = SolidColorBrush.Parse("#991B1B");
    private static readonly IBrush BrushPrefBg = SolidColorBrush.Parse("#DBEAFE");
    private static readonly IBrush BrushPrefFg = SolidColorBrush.Parse("#1D4ED8");

    private readonly string _projectRoot;
    private readonly string _scenariosDir;
    private readonly string _defaultConfigPath;
    private readonly string _logsDir;

    private readonly SchedulerEngine _engine;
    private readonly DoctorProfileStore _profileStore;
    private readonly DispatcherTimer _pollTimer;

    private HospitalConfig _config;
    private List<(string Label, string FullPath)> _scenarios = new();
    private int _selectedDoctorIdx;
    private bool _suppressScenarioSync;
    private bool _suppressDoctorSync;
    private bool _suppressLogSync;

    private List<ScheduleResult> _results = new();
    private long _browsableCount;
    private long _totalFoundCount;
    private long _currentResultIdx;
    private bool _awaitingCompletion;

    // Horní stavový řádek a záložky
    private readonly TabControl _tabs = new();
    private readonly TextBlock _statusBarText = new() { Text = "Připraveno — vyberte scénář nebo upravte zadání." };
    private readonly TextBlock _headerPill = new() { Text = "Připraveno (IDLE)", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };

    // Karta 1: Zadání a lékaři
    private readonly ComboBox _scenarioCombo = new() { MinWidth = 260 };
    private readonly TextBox _setupWarningsBox = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
    private readonly TextBox _tbHospitalName = new();
    private readonly TextBox _tbDaysCount = new() { Width = 75 };
    private readonly ComboBox _cbStartWeekday = new() { Width = 130 };
    private readonly TextBox _tbWdDay = new() { Width = 65 };
    private readonly TextBox _tbWdNight = new() { Width = 65 };
    private readonly TextBox _tbWeDay = new() { Width = 65 };
    private readonly TextBox _tbWeNight = new() { Width = 65 };
    private readonly CheckBox _chkMaxOne = new() { Content = "Max. 1 směna denně" };
    private readonly CheckBox _chkForbidDan = new() { Content = "Zákaz denní po noční" };

    private readonly StackPanel _qualListPanel = new() { Spacing = 4 };
    private readonly TextBox _tbNewQualName = new() { Watermark = "Název atestace", Width = 140 };
    private readonly TextBox _tbNewQualMin = new() { Text = "1", Width = 50 };
    private readonly ComboBox _cbNewQualScope = new() { Width = 90 };

    private readonly StackPanel _pairListPanel = new() { Spacing = 4 };
    private readonly ComboBox _cbNewPairType = new() { Width = 145 };
    private readonly TextBox _tbNewPairA = new() { Watermark = "Lékař A", Width = 100 };
    private readonly TextBox _tbNewPairTargets = new() { Watermark = "Cíloví (čárkou)", Width = 130 };
    private readonly ComboBox _cbNewPairScope = new() { Width = 95 };

    private readonly ListBox _doctorListBox = new() { Width = 155 };
    private readonly ComboBox _savedProfilesCombo = new() { MinWidth = 145 };
    private readonly CheckBox _chkAutoRemember = new() { Content = "Auto-uložit profily", IsChecked = true };
    private readonly TextBox _tbDocName = new() { Width = 140 };
    private readonly TextBox _tbDocQuals = new() { Width = 180 };
    private readonly TextBox _tbDocMinTot = new() { Width = 65 };
    private readonly TextBox _tbDocMaxTot = new() { Width = 65, Watermark = "-" };
    private readonly TextBox _tbDocMinWk = new() { Width = 65 };
    private readonly TextBox _tbDocMaxWk = new() { Width = 65, Watermark = "-" };
    private readonly TextBox _tbDocMinDw = new() { Width = 65 };
    private readonly TextBox _tbDocMinNw = new() { Width = 65 };
    private readonly TextBox _tbDocMaxCd = new() { Width = 65, Watermark = "-" };
    private readonly TextBox _tbDocMaxCn = new() { Width = 65, Watermark = "-" };
    private readonly StackPanel _docGridPanel = new() { Spacing = 3 };

    // Karta 2: Výpočet a řízení
    private readonly TextBox _tbWorkers = new() { Width = 65, Text = "4" };
    private readonly ComboBox _cbSearchMode = new() { Width = 165 };
    private readonly TextBlock _lblExecParam = new() { Text = "Limit N:", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _tbExecParam = new() { Width = 85, Text = "10" };
    private readonly Button _btnStart = new() { Content = "Spustit generování" };
    private readonly Button _btnPause = new() { Content = "Pozastavit", IsEnabled = false };
    private readonly Button _btnResume = new() { Content = "Obnovit", IsEnabled = false };
    private readonly Button _btnRestart = new() { Content = "Restartovat s aktuální konfigurací" };
    private readonly Button _btnStop = new() { Content = "Zastavit", IsEnabled = false };
    private readonly TextBox _execWarningsBox = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 85 };

    private readonly TextBlock _mState = new() { Text = "Připraveno (IDLE)", FontWeight = FontWeight.Bold };
    private readonly TextBlock _mElapsed = new() { Text = "0.00 s" };
    private readonly TextBlock _mFound = new() { Text = "0", FontWeight = FontWeight.Bold };
    private readonly TextBlock _mBranches = new() { Text = "0" };
    private readonly TextBlock _mTasks = new() { Text = "0 / 0" };
    private readonly TextBlock _mLog = new() { Text = "-" };
    private readonly StackPanel _workersTablePanel = new() { Spacing = 3 };

    // Karta 3: Nalezené rozpisy
    private readonly TextBlock _resNavLabel = new() { Text = "Rozpis 0 z 0", FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _tbJumpResult = new() { Width = 105, Watermark = "Číslo #" };
    private readonly TextBlock _resScoreLabel = new() { Text = "Skóre preferencí: -", VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _resCalendarPanel = new() { Spacing = 2 };
    private readonly StackPanel _resWorkloadPanel = new() { Spacing = 2 };

    // Karta 4: Historie a analýza logů
    private readonly ComboBox _logFilesCombo = new() { MinWidth = 300 };
    private readonly Border _logBanner = new() { Padding = new Thickness(10), CornerRadius = new CornerRadius(6), IsVisible = false };
    private readonly TextBlock _logBannerText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _logWorkersPanel = new() { Spacing = 2 };
    private readonly StackPanel _logEventsPanel = new() { Spacing = 2 };

    public MainWindow()
    {
        _projectRoot = ProjectPaths.FindProjectRoot();
        _scenariosDir = Path.Combine(_projectRoot, "config", "scenarios");
        _defaultConfigPath = Path.Combine(_projectRoot, "config", "default_config.json");
        _logsDir = Path.Combine(_projectRoot, "logs");

        _engine = new SchedulerEngine(_logsDir);
        _profileStore = new DoctorProfileStore(Path.Combine(_projectRoot, "data", "doctor_profiles.json"));
        _config = File.Exists(_defaultConfigPath) ? ConfigLoader.LoadFromFile(_defaultConfigPath) : new HospitalConfig();

        Title = "Plánování směn v malé nemocnici (C# / .NET 8.0)";
        Width = 1180;
        Height = 800;
        MinWidth = 900;
        MinHeight = 640;
        Background = BrushBg;

        BuildLayout();
        PopulateStaticControls();
        LoadScenarioList();
        RefreshSavedProfiles();
        SyncConfigToUi();
        RefreshStatusOnce();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _pollTimer.Tick += (_, _) => PollEngineStatus();

        Closing += (_, _) =>
        {
            _pollTimer.Stop();
            _engine.ShutdownImmediately();
        };
    }

    private void BuildLayout()
    {
        var root = new DockPanel();

        // Hlavička
        var header = new Border
        {
            Background = BrushPrimary,
            Padding = new Thickness(16, 10),
            Child = new DockPanel
            {
                Children =
                {
                    new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(12, 5),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = _headerPill,
                        [DockPanel.DockProperty] = Dock.Right,
                    },
                    new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = "Plánování směn v malé nemocnici", Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeight.Bold },
                            new TextBlock { Text = "Nativní desktopová aplikace • C# (.NET 8.0) • Paralelní řešič", Foreground = SolidColorBrush.Parse("#DBEAFE"), FontSize = 12 },
                        }
                    }
                }
            }
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Spodní stavový řádek
        var statusBar = new Border
        {
            Background = BrushSurface,
            BorderBrush = BrushBorder,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6),
            Child = _statusBarText,
        };
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);

        // Záložky
        _tabs.Margin = new Thickness(8);
        _tabs.Items.Add(new TabItem { Header = "1. Zadání a lékaři", Content = BuildSetupTab() });
        _tabs.Items.Add(new TabItem { Header = "2. Výpočet a řízení", Content = BuildExecutionTab() });
        _tabs.Items.Add(new TabItem { Header = "3. Nalezené rozpisy", Content = BuildResultsTab() });
        _tabs.Items.Add(new TabItem { Header = "4. Historie a analýza logů", Content = BuildLogsTab() });
        _tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, _tabs)) return;
            if (_tabs.SelectedIndex == 2) RefreshResultsFromEngine();
            if (_tabs.SelectedIndex == 3) RefreshLogList();
        };

        root.Children.Add(_tabs);
        Content = root;
    }

    private static Border MakeCard(string title, Control body)
    {
        var sp = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrEmpty(title))
        {
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.Bold, FontSize = 14, Foreground = BrushPrimary });
        }
        sp.Children.Add(body);
        return new Border
        {
            Background = BrushSurface,
            BorderBrush = BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = sp,
        };
    }

    private static StackPanel Labeled(string label, Control ctrl)
    {
        return new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 8, 6),
            Children =
            {
                new TextBlock { Text = label, FontSize = 11, Foreground = SolidColorBrush.Parse("#475569") },
                ctrl,
            }
        };
    }

    private Control BuildSetupTab()
    {
        _scenarioCombo.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _scenarioCombo) && !_suppressScenarioSync)
            {
                LoadSelectedScenario();
            }
        };

        var btnOpenJson = new Button { Content = "Načíst JSON..." };
        btnOpenJson.Click += async (_, _) => await OpenConfigJsonAsync();

        var btnSaveJson = new Button { Content = "Uložit JSON..." };
        btnSaveJson.Click += async (_, _) => await SaveConfigJsonAsync();

        var btnValidate = new Button { Content = "Ověřit zadání" };
        btnValidate.Click += (_, _) => ValidateCurrentConfig();

        var btnGoRun = new Button { Content = "Spustit výpočet >>", Background = SolidColorBrush.Parse("#15803D"), Foreground = Brushes.White };
        btnGoRun.Click += (_, _) => { SyncUiToConfig(); _tabs.SelectedIndex = 1; };

        var topBar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "Scénář:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                _scenarioCombo,
                btnOpenJson,
                btnSaveJson,
                btnValidate,
                btnGoRun,
            }
        };
        foreach (Control c in topBar.Children) c.Margin = new Thickness(0, 0, 6, 4);

        // Levý sloupec: parametry oddělení, atestace, párová pravidla
        var deptParams = new WrapPanel
        {
            Children =
            {
                Labeled("Název oddělení", _tbHospitalName),
                Labeled("Počet dnů (1–90)", _tbDaysCount),
                Labeled("Počáteční den", _cbStartWeekday),
                Labeled("Po–Pá denní", _tbWdDay),
                Labeled("Po–Pá noční", _tbWdNight),
                Labeled("So–Ne denní", _tbWeDay),
                Labeled("So–Ne noční", _tbWeNight),
            }
        };
        _tbHospitalName.Width = 220;
        _tbDaysCount.LostFocus += (_, _) => { SyncUiToConfig(); RenderDoctorGrid(); };
        _cbStartWeekday.SelectionChanged += (_, _) => { if (!_suppressDoctorSync) { SyncUiToConfig(); RenderDoctorGrid(); } };

        var btnAddQual = new Button { Content = "Přidat" };
        btnAddQual.Click += (_, _) => AddQualificationReq();
        var qualAddRow = new WrapPanel { Children = { _tbNewQualName, _tbNewQualMin, _cbNewQualScope, btnAddQual } };
        foreach (Control c in qualAddRow.Children) c.Margin = new Thickness(0, 0, 4, 4);

        var btnAddPair = new Button { Content = "Přidat" };
        btnAddPair.Click += (_, _) => AddPairRule();
        var pairAddRow = new WrapPanel { Children = { _cbNewPairType, _tbNewPairA, _tbNewPairTargets, _cbNewPairScope, btnAddPair } };
        foreach (Control c in pairAddRow.Children) c.Margin = new Thickness(0, 0, 4, 4);

        var leftCol = new StackPanel
        {
            Children =
            {
                MakeCard("Parametry oddělení a období", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        deptParams,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _chkMaxOne, _chkForbidDan } },
                    }
                }),
                MakeCard("Požadavky na atestace", new StackPanel { Spacing = 6, Children = { _qualListPanel, qualAddRow } }),
                MakeCard("Párová pravidla mezi lékaři", new StackPanel { Spacing = 6, Children = { _pairListPanel, pairAddRow } }),
            }
        };

        // Pravý sloupec: lékaři, paměť profilů a klikací mřížka
        var btnAddDoc = new Button { Content = "+ Přidat lékaře" };
        btnAddDoc.Click += (_, _) => AddDoctor();
        var btnRemDoc = new Button { Content = "Odebrat lékaře" };
        btnRemDoc.Click += (_, _) => RemoveSelectedDoctor();
        var btnSaveProfiles = new Button { Content = "Uložit profily" };
        btnSaveProfiles.Click += (_, _) => SaveAllProfiles();
        var btnLoadProfile = new Button { Content = "Načíst z paměti" };
        btnLoadProfile.Click += (_, _) => LoadProfileIntoConfig();

        var profileRow = new WrapPanel { Children = { btnAddDoc, btnRemDoc, btnSaveProfiles, _savedProfilesCombo, btnLoadProfile, _chkAutoRemember } };
        foreach (Control c in profileRow.Children) c.Margin = new Thickness(0, 0, 6, 4);

        _doctorListBox.SelectionChanged += (_, _) =>
        {
            if (_suppressDoctorSync) return;
            SyncDoctorFieldsToConfig();
            if (_doctorListBox.SelectedIndex >= 0 && _doctorListBox.SelectedIndex < _config.Doctors.Count)
            {
                _selectedDoctorIdx = _doctorListBox.SelectedIndex;
                RenderDoctorEditor();
            }
        };

        var docFields = new WrapPanel
        {
            Children =
            {
                Labeled("Jméno", _tbDocName),
                Labeled("Atestace (čárkou)", _tbDocQuals),
                Labeled("Min. celkem", _tbDocMinTot),
                Labeled("Max. celkem", _tbDocMaxTot),
                Labeled("Min./týden", _tbDocMinWk),
                Labeled("Max./týden", _tbDocMaxWk),
                Labeled("Min. den/t.", _tbDocMinDw),
                Labeled("Min. noc/t.", _tbDocMinNw),
                Labeled("Max. dnů v ř.", _tbDocMaxCd),
                Labeled("Max. nocí v ř.", _tbDocMaxCn),
            }
        };

        var btnAll = new Button { Content = "Vše dostupné" };
        btnAll.Click += (_, _) => ApplyDoctorPreset("ALL");
        var btnDay = new Button { Content = "Jen denní" };
        btnDay.Click += (_, _) => ApplyDoctorPreset("DAY");
        var btnNight = new Button { Content = "Jen noční" };
        btnNight.Click += (_, _) => ApplyDoctorPreset("NIGHT");
        var btnNoWe = new Button { Content = "Bez víkendů" };
        btnNoWe.Click += (_, _) => ApplyDoctorPreset("NO_WEEKEND");

        var presetRow = new WrapPanel { Children = { btnAll, btnDay, btnNight, btnNoWe } };
        foreach (Control c in presetRow.Children) c.Margin = new Thickness(0, 0, 6, 4);

        var doctorSplit = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("165,*"),
        };
        var docListBorder = new Border { BorderBrush = BrushBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 10, 0), Child = _doctorListBox };
        Grid.SetColumn(docListBorder, 0);
        doctorSplit.Children.Add(docListBorder);

        var gridScroll = new ScrollViewer { MaxHeight = 250, Content = _docGridPanel };
        var docEditorPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                docFields,
                presetRow,
                new TextBlock { Text = "Kliknutím přepínáte: Dostupný (zelená) → Nedostupný (červená) → Preferuje (modrá)", FontSize = 11, Foreground = SolidColorBrush.Parse("#475569") },
                new Border { BorderBrush = BrushBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Child = gridScroll },
            }
        };
        Grid.SetColumn(docEditorPanel, 1);
        doctorSplit.Children.Add(docEditorPanel);

        var rightCol = MakeCard("Lékaři, paměť profilů a mřížka dostupnosti", new StackPanel { Spacing = 8, Children = { profileRow, doctorSplit } });
        leftCol.Margin = new Thickness(0, 0, 10, 0);

        var mainGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,1.35*"),
        };
        Grid.SetColumn(leftCol, 0);
        Grid.SetColumn(rightCol, 1);
        mainGrid.Children.Add(leftCol);
        mainGrid.Children.Add(rightCol);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(4),
                Children =
                {
                    MakeCard("", topBar),
                    MakeCard("Předběžná kontrola zadání", _setupWarningsBox),
                    mainGrid,
                }
            }
        };
    }

    private Control BuildExecutionTab()
    {
        _cbSearchMode.SelectionChanged += (_, _) => UpdateExecParamState();

        _btnStart.Background = SolidColorBrush.Parse("#15803D");
        _btnStart.Foreground = Brushes.White;
        _btnStart.Click += (_, _) => StartSolver();

        _btnPause.Click += (_, _) => { _engine.Pause(); RefreshStatusOnce(); SetStatus("Výpočet pozastaven."); };
        _btnResume.Click += (_, _) => { _engine.Resume(); _awaitingCompletion = true; _pollTimer.Start(); RefreshStatusOnce(); SetStatus("Výpočet obnoven."); };
        _btnRestart.Click += (_, _) => RestartSolver();
        _btnStop.Click += (_, _) => { _engine.Stop(); RefreshStatusOnce(); SetStatus("Výpočet zastaven."); };

        int maxWorkers = HospitalConfig.MachineMaxWorkers;
        _tbWorkers.LostFocus += (_, _) =>
        {
            int clamped = Math.Clamp(ParseInt(_tbWorkers.Text, Math.Min(4, maxWorkers)), 1, maxWorkers);
            _tbWorkers.Text = clamped.ToString();
        };

        var paramRow = new WrapPanel
        {
            Children =
            {
                new TextBlock { Text = $"Počet worker vláken (1–{maxWorkers} dle CPU):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                _tbWorkers,
                new TextBlock { Text = "Režim hledání:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) },
                _cbSearchMode,
                _lblExecParam,
                _tbExecParam,
            }
        };
        foreach (Control c in paramRow.Children) c.Margin = new Thickness(c.Margin.Left, 0, 6, 4);

        var ctrlRow = new WrapPanel { Children = { _btnStart, _btnPause, _btnResume, _btnRestart, _btnStop } };
        foreach (Control c in ctrlRow.Children) c.Margin = new Thickness(0, 0, 6, 4);

        var metricsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };
        AddMetricCell(metricsGrid, 0, 0, "Stav:", _mState);
        AddMetricCell(metricsGrid, 0, 1, "Uplynulý čas:", _mElapsed);
        AddMetricCell(metricsGrid, 0, 2, "Nalezené rozpisy:", _mFound);
        AddMetricCell(metricsGrid, 1, 0, "Prohledané větve:", _mBranches);
        AddMetricCell(metricsGrid, 1, 1, "Úlohy (hotové / celkem):", _mTasks);
        AddMetricCell(metricsGrid, 1, 2, "Deník událostí:", _mLog);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(4),
                Children =
                {
                    MakeCard("Parametry a řízení paralelního výpočtu", new StackPanel { Spacing = 8, Children = { paramRow, ctrlRow } }),
                    MakeCard("Předběžná kontrola a varování", _execWarningsBox),
                    MakeCard("Živý přehled výpočtu", metricsGrid),
                    MakeCard("Stav worker vláken", _workersTablePanel),
                }
            }
        };
    }

    private static void AddMetricCell(Grid grid, int row, int col, string label, TextBlock valueBlock)
    {
        var panel = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 12, 8),
            Children =
            {
                new TextBlock { Text = label, FontSize = 11, Foreground = SolidColorBrush.Parse("#475569") },
                valueBlock,
            }
        };
        Grid.SetRow(panel, row);
        Grid.SetColumn(panel, col);
        grid.Children.Add(panel);
    }

    private Control BuildResultsTab()
    {
        var btnFirst = new Button { Content = "<<" };
        btnFirst.Click += (_, _) => { if (_browsableCount > 0) { _currentResultIdx = 0; RenderCurrentResult(); } };
        var btnPrev = new Button { Content = "<" };
        btnPrev.Click += (_, _) => { if (_currentResultIdx > 0) { _currentResultIdx--; RenderCurrentResult(); } };
        var btnNext = new Button { Content = ">" };
        btnNext.Click += (_, _) => { if (_currentResultIdx < _browsableCount - 1) { _currentResultIdx++; RenderCurrentResult(); } };
        var btnLast = new Button { Content = ">>" };
        btnLast.Click += (_, _) => { if (_browsableCount > 0) { _currentResultIdx = _browsableCount - 1; RenderCurrentResult(); } };

        void JumpToTypedResult()
        {
            if (_browsableCount <= 0) return;
            string cleaned = (_tbJumpResult.Text ?? "").Replace(" ", "").Replace("\u00A0", "").Replace(",", "").Trim();
            if (long.TryParse(cleaned, out long num))
            {
                _currentResultIdx = Math.Clamp(num - 1, 0, _browsableCount - 1);
                RenderCurrentResult();
            }
        }

        var btnJump = new Button { Content = "Přejít" };
        btnJump.Click += (_, _) => JumpToTypedResult();
        _tbJumpResult.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                JumpToTypedResult();
                e.Handled = true;
            }
        };

        var btnRefresh = new Button { Content = "Načíst výsledky" };
        btnRefresh.Click += (_, _) => RefreshResultsFromEngine();
        var btnExportHtml = new Button { Content = "Exportovat HTML (pro lékaře)...", Background = BrushPrimary, Foreground = Brushes.White };
        btnExportHtml.Click += async (_, _) => await ExportResultsHtmlAsync();
        var btnExportJson = new Button { Content = "Exportovat JSON..." };
        btnExportJson.Click += async (_, _) => await ExportResultsJsonAsync();

        var navRow = new WrapPanel
        {
            Children =
            {
                btnFirst,
                btnPrev,
                _resNavLabel,
                btnNext,
                btnLast,
                new TextBlock { Text = "Přejít na #:", VerticalAlignment = VerticalAlignment.Center },
                _tbJumpResult,
                btnJump,
                _resScoreLabel,
                btnRefresh,
                btnExportHtml,
                btnExportJson,
            }
        };
        foreach (Control c in navRow.Children) c.Margin = new Thickness(0, 0, 8, 4);

        var split = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.2*,*"),
        };
        var calCard = MakeCard("Kalendář obsazení směn", new ScrollViewer { MaxHeight = 520, Content = _resCalendarPanel });
        calCard.Margin = new Thickness(0, 0, 10, 8);
        var wkCard = MakeCard("Souhrn služeb podle lékařů", new ScrollViewer { MaxHeight = 520, Content = _resWorkloadPanel });
        Grid.SetColumn(calCard, 0);
        Grid.SetColumn(wkCard, 1);
        split.Children.Add(calCard);
        split.Children.Add(wkCard);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(4),
                Children = { MakeCard("Navigace a export rozpisů", navRow), split }
            }
        };
    }

    private Control BuildLogsTab()
    {
        var btnAnalyze = new Button { Content = "Analyzovat log", Background = BrushPrimary, Foreground = Brushes.White };
        btnAnalyze.Click += (_, _) => AnalyzeSelectedLog();
        var btnRefresh = new Button { Content = "Obnovit seznam" };
        btnRefresh.Click += (_, _) => RefreshLogList();
        _logFilesCombo.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _logFilesCombo) && !_suppressLogSync)
            {
                AnalyzeSelectedLog();
            }
        };

        var bar = new WrapPanel { Children = { new TextBlock { Text = "Deník běhu:", VerticalAlignment = VerticalAlignment.Center }, _logFilesCombo, btnAnalyze, btnRefresh } };
        foreach (Control c in bar.Children) c.Margin = new Thickness(0, 0, 8, 4);

        _logBanner.Child = _logBannerText;

        var split = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,1.3*"),
        };
        var workersCard = MakeCard("Statistiky workerů", new ScrollViewer { MaxHeight = 460, Content = _logWorkersPanel });
        workersCard.Margin = new Thickness(0, 0, 10, 8);
        var eventsCard = MakeCard("Události běhu (posledních 200)", new ScrollViewer { MaxHeight = 460, Content = _logEventsPanel });
        Grid.SetColumn(workersCard, 0);
        Grid.SetColumn(eventsCard, 1);
        split.Children.Add(workersCard);
        split.Children.Add(eventsCard);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(4),
                Children = { MakeCard("Výběr JSONL deníku", bar), _logBanner, split }
            }
        };
    }

    private void PopulateStaticControls()
    {
        _cbStartWeekday.ItemsSource = ShiftConstants.WeekdayNamesCs;
        _cbNewQualScope.ItemsSource = new[] { "ALL", "DAY", "NIGHT" };
        _cbNewQualScope.SelectedIndex = 0;

        _cbNewPairType.ItemsSource = new[] { "NEVER_TOGETHER", "TOGETHER_WITH_ANY" };
        _cbNewPairType.SelectedIndex = 0;

        _cbNewPairScope.ItemsSource = new[] { "ALWAYS", "WEEKDAYS", "WEEKENDS" };
        _cbNewPairScope.SelectedIndex = 0;

        _cbSearchMode.ItemsSource = new[] { "BEZ OMEZENÍ", "LIMIT N", "TIMEOUT X (s)" };
        _cbSearchMode.SelectedIndex = 1;
    }

    private void LoadScenarioList()
    {
        _scenarios.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_scenariosDir))
        {
            var files = Directory.GetFiles(_scenariosDir, "*.json").OrderBy(f => Path.GetFileName(f)).ToList();
            foreach (var (prefix, label) in ScenarioOrder)
            {
                foreach (var f in files)
                {
                    if (Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && used.Add(f))
                    {
                        _scenarios.Add((label, f));
                    }
                }
            }
            foreach (var f in files)
            {
                if (used.Add(f)) _scenarios.Add((Path.GetFileName(f), f));
            }
        }
        if (File.Exists(_defaultConfigPath))
        {
            _scenarios.Add(("Výchozí konfigurace", _defaultConfigPath));
        }

        _suppressScenarioSync = true;
        try
        {
            _scenarioCombo.ItemsSource = _scenarios.Select(s => s.Label).ToList();
            if (_scenarios.Count > 0)
            {
                int defaultIdx = _scenarios.FindIndex(s => string.Equals(s.FullPath, _defaultConfigPath, StringComparison.OrdinalIgnoreCase));
                _scenarioCombo.SelectedIndex = defaultIdx >= 0 ? defaultIdx : 0;
            }
        }
        finally
        {
            _suppressScenarioSync = false;
        }
    }

    private void LoadSelectedScenario()
    {
        if (_scenarioCombo.SelectedIndex < 0 || _scenarioCombo.SelectedIndex >= _scenarios.Count) return;
        try
        {
            var (label, path) = _scenarios[_scenarioCombo.SelectedIndex];
            _config = ConfigLoader.LoadFromFile(path);
            _selectedDoctorIdx = 0;
            SyncConfigToUi();
            ValidateCurrentConfig();
            SetStatus($"Načten scénář: {label}");
        }
        catch (Exception ex)
        {
            SetStatus($"Chyba načítání scénáře: {ex.Message}");
        }
    }

    private void SyncConfigToUi()
    {
        _suppressDoctorSync = true;
        try
        {
            _tbHospitalName.Text = _config.HospitalName;
            _tbDaysCount.Text = _config.DaysCount.ToString();
            _cbStartWeekday.SelectedIndex = ((_config.StartWeekday % 7) + 7) % 7;
            _tbWdDay.Text = _config.WeekdayDayDoctors.ToString();
            _tbWdNight.Text = _config.WeekdayNightDoctors.ToString();
            _tbWeDay.Text = _config.WeekendDayDoctors.ToString();
            _tbWeNight.Text = _config.WeekendNightDoctors.ToString();
            _chkMaxOne.IsChecked = _config.MaxOneShiftPerDay;
            _chkForbidDan.IsChecked = _config.ForbidDayAfterNight;

            _tbWorkers.Text = _config.WorkerCount.ToString();
            _cbSearchMode.SelectedIndex = _config.SearchMode switch
            {
                ConfigConstants.ModeUnlimited => 0,
                ConfigConstants.ModeTimeout => 2,
                _ => 1,
            };
            UpdateExecParamState();
            RenderQualList();
            RenderPairList();
            RenderDoctorList();
            RenderDoctorEditor();
        }
        finally
        {
            _suppressDoctorSync = false;
        }
    }

    private void UpdateExecParamState()
    {
        if (_cbSearchMode.SelectedIndex == 0)
        {
            _lblExecParam.Text = "Parametr (neaktivní):";
            _tbExecParam.IsEnabled = false;
        }
        else if (_cbSearchMode.SelectedIndex == 2)
        {
            _lblExecParam.Text = "Timeout X (s):";
            _tbExecParam.IsEnabled = true;
            _tbExecParam.Text = _config.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            _lblExecParam.Text = "Limit N:";
            _tbExecParam.IsEnabled = true;
            _tbExecParam.Text = _config.SolutionLimit.ToString();
        }
    }

    private void SyncUiToConfig()
    {
        _config.HospitalName = string.IsNullOrWhiteSpace(_tbHospitalName.Text) ? "Nemocniční oddělení" : _tbHospitalName.Text.Trim();
        _config.DaysCount = Math.Clamp(ParseInt(_tbDaysCount.Text, 7), 1, 90);
        _config.StartWeekday = Math.Max(0, _cbStartWeekday.SelectedIndex);
        _config.WeekdayDayDoctors = Math.Max(0, ParseInt(_tbWdDay.Text, 1));
        _config.WeekdayNightDoctors = Math.Max(0, ParseInt(_tbWdNight.Text, 1));
        _config.WeekendDayDoctors = Math.Max(0, ParseInt(_tbWeDay.Text, 1));
        _config.WeekendNightDoctors = Math.Max(0, ParseInt(_tbWeNight.Text, 1));
        _config.MaxOneShiftPerDay = _chkMaxOne.IsChecked ?? true;
        _config.ForbidDayAfterNight = _chkForbidDan.IsChecked ?? true;

        int maxWorkers = HospitalConfig.MachineMaxWorkers;
        _config.WorkerCount = Math.Clamp(ParseInt(_tbWorkers.Text, Math.Min(4, maxWorkers)), 1, maxWorkers);
        _tbWorkers.Text = _config.WorkerCount.ToString();
        _config.SearchMode = _cbSearchMode.SelectedIndex switch
        {
            0 => ConfigConstants.ModeUnlimited,
            2 => ConfigConstants.ModeTimeout,
            _ => ConfigConstants.ModeLimit,
        };
        if (_config.SearchMode == ConfigConstants.ModeTimeout)
        {
            if (double.TryParse((_tbExecParam.Text ?? "10").Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out double t) && t > 0)
                _config.TimeoutSeconds = t;
        }
        else if (_config.SearchMode == ConfigConstants.ModeLimit)
        {
            _config.SolutionLimit = Math.Max(1, ParseInt(_tbExecParam.Text, 10));
        }

        SyncDoctorFieldsToConfig();
        foreach (var d in _config.Doctors) d.EnsureDays(_config.DaysCount);
    }

    private void SyncDoctorFieldsToConfig()
    {
        if (_selectedDoctorIdx < 0 || _selectedDoctorIdx >= _config.Doctors.Count) return;
        var doc = _config.Doctors[_selectedDoctorIdx];
        if (!string.IsNullOrWhiteSpace(_tbDocName.Text)) doc.Name = _tbDocName.Text.Trim();
        doc.Qualifications = (_tbDocQuals.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        doc.MinShiftsTotal = Math.Max(0, ParseInt(_tbDocMinTot.Text, 0));
        doc.MaxShiftsTotal = ParseNullableInt(_tbDocMaxTot.Text);
        doc.MinShiftsPerWeek = Math.Max(0, ParseInt(_tbDocMinWk.Text, 0));
        doc.MaxShiftsPerWeek = ParseNullableInt(_tbDocMaxWk.Text);
        doc.MinDayShiftsPerWeek = Math.Max(0, ParseInt(_tbDocMinDw.Text, 0));
        doc.MinNightShiftsPerWeek = Math.Max(0, ParseInt(_tbDocMinNw.Text, 0));
        doc.MaxConsecutiveDays = ParseNullableInt(_tbDocMaxCd.Text);
        doc.MaxConsecutiveNights = ParseNullableInt(_tbDocMaxCn.Text);
    }

    private void RenderQualList()
    {
        _qualListPanel.Children.Clear();
        for (int i = 0; i < _config.QualificationRequirements.Count; i++)
        {
            int idx = i;
            var q = _config.QualificationRequirements[i];
            var btn = new Button { Content = "×", Padding = new Thickness(6, 2) };
            btn.Click += (_, _) => { _config.QualificationRequirements.RemoveAt(idx); RenderQualList(); };
            _qualListPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new TextBlock { Text = $"{q.Qualification} (min {q.MinCount}, {q.ShiftScope})", VerticalAlignment = VerticalAlignment.Center }, btn }
            });
        }
    }

    private void RenderPairList()
    {
        _pairListPanel.Children.Clear();
        for (int i = 0; i < _config.PairRules.Count; i++)
        {
            int idx = i;
            var r = _config.PairRules[i];
            string label = r.RuleType == ConfigConstants.RuleNeverTogether ? "nesmí s" : "musí s jedním z";
            var btn = new Button { Content = "×", Padding = new Thickness(6, 2) };
            btn.Click += (_, _) => { _config.PairRules.RemoveAt(idx); RenderPairList(); };
            _pairListPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new TextBlock { Text = $"{r.DoctorA} {label} [{string.Join(", ", r.TargetDoctors)}] ({r.DayScope})", VerticalAlignment = VerticalAlignment.Center }, btn }
            });
        }
    }

    private void RenderDoctorList()
    {
        bool prev = _suppressDoctorSync;
        _suppressDoctorSync = true;
        try
        {
            _doctorListBox.ItemsSource = _config.Doctors.Select(d => d.Name).ToList();
            if (_config.Doctors.Count > 0)
            {
                _selectedDoctorIdx = Math.Clamp(_selectedDoctorIdx, 0, _config.Doctors.Count - 1);
                _doctorListBox.SelectedIndex = _selectedDoctorIdx;
            }
        }
        finally
        {
            _suppressDoctorSync = prev;
        }
    }

    private void RenderDoctorEditor()
    {
        if (_selectedDoctorIdx < 0 || _selectedDoctorIdx >= _config.Doctors.Count)
        {
            _docGridPanel.Children.Clear();
            return;
        }
        var doc = _config.Doctors[_selectedDoctorIdx];
        doc.EnsureDays(_config.DaysCount);

        _tbDocName.Text = doc.Name;
        _tbDocQuals.Text = string.Join(", ", doc.Qualifications);
        _tbDocMinTot.Text = doc.MinShiftsTotal.ToString();
        _tbDocMaxTot.Text = doc.MaxShiftsTotal?.ToString() ?? "";
        _tbDocMinWk.Text = doc.MinShiftsPerWeek.ToString();
        _tbDocMaxWk.Text = doc.MaxShiftsPerWeek?.ToString() ?? "";
        _tbDocMinDw.Text = doc.MinDayShiftsPerWeek.ToString();
        _tbDocMinNw.Text = doc.MinNightShiftsPerWeek.ToString();
        _tbDocMaxCd.Text = doc.MaxConsecutiveDays?.ToString() ?? "";
        _tbDocMaxCn.Text = doc.MaxConsecutiveNights?.ToString() ?? "";
        RenderDoctorGrid();
    }

    private void RenderDoctorGrid()
    {
        _docGridPanel.Children.Clear();
        if (_selectedDoctorIdx < 0 || _selectedDoctorIdx >= _config.Doctors.Count) return;
        var doc = _config.Doctors[_selectedDoctorIdx];
        doc.EnsureDays(_config.DaysCount);

        for (int dayIdx = 0; dayIdx < _config.DaysCount; dayIdx++)
        {
            int d = dayIdx;
            string wdName = ShiftConstants.WeekdayNamesCs[_config.GetWeekday(d)];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*,*") };
            row.Children.Add(new TextBlock { Text = $"Den {d + 1} ({wdName})", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });

            var dayBtn = CreateSlotButton(doc.GetSlotState(d, ShiftConstants.ShiftDay), () =>
            {
                doc.SetSlotState(d, ShiftConstants.ShiftDay, NextState(doc.GetSlotState(d, ShiftConstants.ShiftDay)));
                RenderDoctorGrid();
            });
            dayBtn.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(dayBtn, 1);
            row.Children.Add(dayBtn);

            var nightBtn = CreateSlotButton(doc.GetSlotState(d, ShiftConstants.ShiftNight), () =>
            {
                doc.SetSlotState(d, ShiftConstants.ShiftNight, NextState(doc.GetSlotState(d, ShiftConstants.ShiftNight)));
                RenderDoctorGrid();
            });
            Grid.SetColumn(nightBtn, 2);
            row.Children.Add(nightBtn);

            _docGridPanel.Children.Add(row);
        }
    }

    private static Button CreateSlotButton(string state, Action onClick)
    {
        var (text, bg, fg) = state switch
        {
            ShiftConstants.StateUnavailable => ("Nedostupný", BrushUnavailBg, BrushUnavailFg),
            ShiftConstants.StatePreferred => ("Preferuje", BrushPrefBg, BrushPrefFg),
            _ => ("Dostupný", BrushAvailBg, BrushAvailFg),
        };
        var btn = new Button
        {
            Content = text,
            Background = bg,
            Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(6, 3),
            FontSize = 12,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static string NextState(string current) => current switch
    {
        ShiftConstants.StateAvailable => ShiftConstants.StateUnavailable,
        ShiftConstants.StateUnavailable => ShiftConstants.StatePreferred,
        _ => ShiftConstants.StateAvailable,
    };

    private void AddQualificationReq()
    {
        string name = (_tbNewQualName.Text ?? "").Trim();
        if (string.IsNullOrEmpty(name)) return;
        int minCount = Math.Max(1, ParseInt(_tbNewQualMin.Text, 1));
        string scope = _cbNewQualScope.SelectedItem?.ToString() ?? "ALL";
        _config.QualificationRequirements.Add(new QualificationRequirement(name, minCount, scope));
        _tbNewQualName.Text = "";
        RenderQualList();
    }

    private void AddPairRule()
    {
        string docA = (_tbNewPairA.Text ?? "").Trim();
        var targets = (_tbNewPairTargets.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        if (string.IsNullOrEmpty(docA) || targets.Count == 0) return;
        string type = _cbNewPairType.SelectedItem?.ToString() ?? ConfigConstants.RuleNeverTogether;
        string scope = _cbNewPairScope.SelectedItem?.ToString() ?? ConfigConstants.ScopeAlways;
        _config.PairRules.Add(new PairRule(type, docA, targets, scope));
        _tbNewPairA.Text = "";
        _tbNewPairTargets.Text = "";
        RenderPairList();
    }

    private void AddDoctor()
    {
        SyncDoctorFieldsToConfig();
        var doc = new Doctor($"Lékař {_config.Doctors.Count + 1}");
        doc.EnsureDays(_config.DaysCount);
        _config.Doctors.Add(doc);
        _selectedDoctorIdx = _config.Doctors.Count - 1;
        RenderDoctorList();
        RenderDoctorEditor();
    }

    private void RemoveSelectedDoctor()
    {
        if (_selectedDoctorIdx < 0 || _selectedDoctorIdx >= _config.Doctors.Count) return;
        _config.Doctors.RemoveAt(_selectedDoctorIdx);
        _selectedDoctorIdx = Math.Max(0, _selectedDoctorIdx - 1);
        RenderDoctorList();
        RenderDoctorEditor();
    }

    private void ApplyDoctorPreset(string preset)
    {
        if (_selectedDoctorIdx < 0 || _selectedDoctorIdx >= _config.Doctors.Count) return;
        var doc = _config.Doctors[_selectedDoctorIdx];
        doc.EnsureDays(_config.DaysCount);
        for (int i = 0; i < _config.DaysCount; i++)
        {
            if (preset == "ALL")
            {
                doc.SetSlotState(i, ShiftConstants.ShiftDay, ShiftConstants.StateAvailable);
                doc.SetSlotState(i, ShiftConstants.ShiftNight, ShiftConstants.StateAvailable);
            }
            else if (preset == "DAY")
            {
                doc.SetSlotState(i, ShiftConstants.ShiftDay, ShiftConstants.StateAvailable);
                doc.SetSlotState(i, ShiftConstants.ShiftNight, ShiftConstants.StateUnavailable);
            }
            else if (preset == "NIGHT")
            {
                doc.SetSlotState(i, ShiftConstants.ShiftDay, ShiftConstants.StateUnavailable);
                doc.SetSlotState(i, ShiftConstants.ShiftNight, ShiftConstants.StateAvailable);
            }
            else if (preset == "NO_WEEKEND" && _config.IsWeekend(i))
            {
                doc.SetSlotState(i, ShiftConstants.ShiftDay, ShiftConstants.StateUnavailable);
                doc.SetSlotState(i, ShiftConstants.ShiftNight, ShiftConstants.StateUnavailable);
            }
        }
        RenderDoctorGrid();
    }

    private void RefreshSavedProfiles()
    {
        var names = _profileStore.ListSavedDoctorNames();
        _savedProfilesCombo.ItemsSource = names;
        if (names.Count > 0) _savedProfilesCombo.SelectedIndex = 0;
    }

    private void SaveAllProfiles()
    {
        SyncUiToConfig();
        int cnt = _profileStore.SaveAllProfilesFromConfig(_config);
        RefreshSavedProfiles();
        SetStatus($"Uloženo {cnt} profilů lékařů do paměti.");
    }

    private void LoadProfileIntoConfig()
    {
        string? name = _savedProfilesCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(name)) return;
        SyncUiToConfig();
        var doc = _profileStore.LoadDoctorForPeriod(name, _config.DaysCount, _config.StartWeekday);
        if (doc == null) return;

        int existing = _config.Doctors.FindIndex(d => string.Equals(d.Name, doc.Name, StringComparison.Ordinal));
        if (existing >= 0)
        {
            _config.Doctors[existing] = doc;
            _selectedDoctorIdx = existing;
        }
        else
        {
            _config.Doctors.Add(doc);
            _selectedDoctorIdx = _config.Doctors.Count - 1;
        }
        RenderDoctorList();
        RenderDoctorEditor();
        SetStatus($"Načten profil lékaře {doc.Name} z paměti.");
    }

    private void ValidateCurrentConfig()
    {
        SyncUiToConfig();
        var warnings = new RuleValidator(_config).ValidateConfiguration();
        ShowWarnings(_setupWarningsBox, warnings);
        ShowWarnings(_execWarningsBox, warnings);
        SetStatus(warnings.Count == 0 ? "Zadání je bez varování." : $"Nalezeno {warnings.Count} varování.");
    }

    private static void ShowWarnings(TextBox box, List<string> warnings)
    {
        box.Text = warnings.Count == 0
            ? "Žádná varování — předběžná kontrola konfigurace proběhla bez konfliktu."
            : string.Join(Environment.NewLine, warnings.Select(w => "- " + w));
    }

    private void StartSolver()
    {
        SyncUiToConfig();
        if (_chkAutoRemember.IsChecked == true)
        {
            try { _profileStore.SaveAllProfilesFromConfig(_config); RefreshSavedProfiles(); } catch { }
        }
        var warnings = new RuleValidator(_config).ValidateConfiguration();
        ShowWarnings(_setupWarningsBox, warnings);
        ShowWarnings(_execWarningsBox, warnings);

        _engine.Start(_config);
        _awaitingCompletion = true;
        _pollTimer.Start();
        RefreshStatusOnce();
        SetStatus($"Výpočet spuštěn ({_config.WorkerCount} worker vláken).");
    }

    private void RestartSolver()
    {
        SyncUiToConfig();
        var warnings = new RuleValidator(_config).ValidateConfiguration();
        ShowWarnings(_setupWarningsBox, warnings);
        ShowWarnings(_execWarningsBox, warnings);

        _engine.Restart(_config);
        _awaitingCompletion = true;
        _pollTimer.Start();
        RefreshStatusOnce();
        SetStatus("Výpočet restartován s aktuální konfigurací.");
    }

    private void PollEngineStatus()
    {
        var st = RefreshStatusOnce();
        if (st.State is not ("RUNNING" or "PAUSED"))
        {
            _pollTimer.Stop();
            if (_awaitingCompletion)
            {
                _awaitingCompletion = false;
                RefreshResultsFromEngine();
                SetStatus($"Výpočet skončil ve stavu {st.State} ({st.ElapsedSeconds:F2} s, nalezeno {st.FoundCount}).");
            }
        }
    }

    private EngineStatus RefreshStatusOnce()
    {
        var st = _engine.GetStatus();
        string label = EngineStateLabels.GetValueOrDefault(st.State, st.State);
        _headerPill.Text = label;
        _mState.Text = label;
        _mElapsed.Text = $"{st.ElapsedSeconds:F2} s";
        _mFound.Text = st.FoundCount.ToString("N0");
        _mBranches.Text = st.ExploredBranches.ToString("N0");
        _mTasks.Text = $"{st.CompletedTasks} / {st.TotalTasks}";
        _mLog.Text = string.IsNullOrEmpty(st.LogFilePath) ? "-" : Path.GetFileName(st.LogFilePath);

        _workersTablePanel.Children.Clear();
        _workersTablePanel.Children.Add(MakeTableRow(new[] { "Worker #", "Thread ID", "Stav", "Úloha", "Větve", "Nalezeno" }, isHeader: true));
        foreach (var w in st.WorkerStatuses)
        {
            _workersTablePanel.Children.Add(MakeTableRow(new[]
            {
                w.WorkerId.ToString(),
                w.ThreadId.ToString(),
                w.State,
                w.TaskId >= 0 ? w.TaskId.ToString() : "-",
                w.ExploredBranches.ToString("N0"),
                w.FoundCount.ToString("N0"),
            }));
        }

        bool running = st.State == "RUNNING";
        bool paused = st.State == "PAUSED";
        _btnStart.IsEnabled = !(running || paused);
        _btnPause.IsEnabled = running;
        _btnResume.IsEnabled = paused;
        _btnStop.IsEnabled = running || paused;
        return st;
    }

    private void RefreshResultsFromEngine()
    {
        var st = _engine.GetStatus();
        _results = _engine.GetResults();
        _browsableCount = _engine.GetBrowsableResultCount();
        _totalFoundCount = Math.Max(st.FoundCount, _browsableCount);
        if (_currentResultIdx >= _browsableCount) _currentResultIdx = 0;
        RenderCurrentResult();
    }

    private void RenderCurrentResult()
    {
        _resCalendarPanel.Children.Clear();
        _resWorkloadPanel.Children.Clear();

        if (_browsableCount <= 0)
        {
            _resNavLabel.Text = _totalFoundCount > 0 ? $"Nalezeno celkem: {_totalFoundCount:N0}" : "Rozpis 0 z 0";
            _resScoreLabel.Text = "Skóre preferencí: -";
            _tbJumpResult.Text = "";
            return;
        }

        _currentResultIdx = Math.Clamp(_currentResultIdx, 0, _browsableCount - 1);
        var res = _engine.GetResultAt(_currentResultIdx);
        if (res == null)
        {
            _resNavLabel.Text = "Rozpis 0 z 0";
            _resScoreLabel.Text = "Skóre preferencí: -";
            return;
        }

        _resNavLabel.Text = _totalFoundCount > _browsableCount
            ? $"Rozpis {_currentResultIdx + 1:N0} z {_browsableCount:N0} dostupných (celkem: {_totalFoundCount:N0})"
            : $"Rozpis {_currentResultIdx + 1:N0} z {_browsableCount:N0}";
        _tbJumpResult.Text = (_currentResultIdx + 1).ToString();
        _resScoreLabel.Text = $"Skóre preferencí: {res.PreferenceScore}";

        _resCalendarPanel.Children.Add(MakeTableRow(new[] { "Den", "Den v týdnu", "Denní (12h)", "Noční (12h)" }, isHeader: true));
        for (int i = 0; i < res.Assignments.Count; i++)
        {
            var a = res.Assignments[i];
            string wd = ShiftConstants.WeekdayNamesCs[_config.GetWeekday(i)];
            _resCalendarPanel.Children.Add(MakeTableRow(new[]
            {
                $"Den {i + 1}",
                wd,
                a.Day.Count > 0 ? string.Join(", ", a.Day) : "-",
                a.Night.Count > 0 ? string.Join(", ", a.Night) : "-",
            }, isAlt: _config.IsWeekend(i)));
        }

        _resWorkloadPanel.Children.Add(MakeTableRow(new[] { "Lékař", "Atestace", "Denní", "Noční", "Celkem" }, isHeader: true));
        foreach (var doc in _config.Doctors)
        {
            var c = res.GetDoctorCounts(doc.Name);
            _resWorkloadPanel.Children.Add(MakeTableRow(new[]
            {
                doc.Name,
                doc.Qualifications.Count > 0 ? string.Join(", ", doc.Qualifications) : "-",
                c.Day.ToString(),
                c.Night.ToString(),
                c.Total.ToString(),
            }));
        }
    }

    private void RefreshLogList()
    {
        _suppressLogSync = true;
        try
        {
            string? previous = _logFilesCombo.SelectedItem?.ToString();
            var files = ActivityLogger.ListLogFiles(_logsDir)
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .Cast<string>()
                .ToList();
            _logFilesCombo.ItemsSource = files;
            if (files.Count > 0)
            {
                int prevIdx = previous != null ? files.IndexOf(previous) : -1;
                _logFilesCombo.SelectedIndex = prevIdx >= 0 ? prevIdx : 0;
            }
            else
            {
                _logFilesCombo.SelectedIndex = -1;
            }
        }
        finally
        {
            _suppressLogSync = false;
        }

        if (_logFilesCombo.SelectedIndex >= 0)
        {
            AnalyzeSelectedLog();
        }
    }

    private void AnalyzeSelectedLog()
    {
        string? file = _logFilesCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(file)) return;
        string fullPath = Path.Combine(_logsDir, Path.GetFileName(file));
        if (!File.Exists(fullPath)) return;

        LogAnalysisResult a;
        try
        {
            a = ActivityLogger.AnalyzeLogFile(fullPath);
        }
        catch (Exception ex)
        {
            _logBanner.IsVisible = true;
            _logBanner.Background = BrushUnavailBg;
            _logBannerText.Foreground = BrushUnavailFg;
            _logBannerText.Text = $"Nepodařilo se načíst log '{file}': {ex.Message}";
            return;
        }

        _logBanner.IsVisible = true;
        if (a.IsCrashSuspected)
        {
            _logBanner.Background = BrushUnavailBg;
            _logBannerText.Foreground = BrushUnavailFg;
            _logBannerText.Text = $"Podezření na přerušení / pád! Stav: {a.RunStatus} | Přerušené úlohy: [{string.Join(", ", a.InterruptedTasks)}] | Poškozené řádky: {a.MalformedLines}";
        }
        else
        {
            _logBanner.Background = BrushAvailBg;
            _logBannerText.Foreground = BrushAvailFg;
            _logBannerText.Text = $"Konzistentní běh ({a.RunStatus}) | Platné události: {a.ValidEventsCount} | Zalogované vzorky: {a.TotalSolutionsFound}";
        }

        _logWorkersPanel.Children.Clear();
        _logWorkersPanel.Children.Add(MakeTableRow(new[] { "Worker", "Převzaté", "Dokončené", "Nalezeno", "Pauzy", "Ukončen" }, isHeader: true));
        foreach (var w in a.Workers)
        {
            _logWorkersPanel.Children.Add(MakeTableRow(new[]
            {
                w.Actor, w.TasksClaimed.ToString(), w.TasksFinished.ToString(), w.SolutionsFound.ToString(), w.Pauses.ToString(), w.Exited ? "Ano" : "Ne"
            }));
        }

        _logEventsPanel.Children.Clear();
        _logEventsPanel.Children.Add(MakeTableRow(new[] { "Čas", "Aktér", "Událost" }, isHeader: true));
        foreach (var e in a.Events.TakeLast(200).Reverse())
        {
            _logEventsPanel.Children.Add(MakeTableRow(new[]
            {
                e.GetValueOrDefault("timestamp")?.ToString() ?? "",
                e.GetValueOrDefault("actor")?.ToString() ?? "",
                e.GetValueOrDefault("event_type")?.ToString() ?? "",
            }));
        }
    }

    private static Border MakeTableRow(string[] cells, bool isHeader = false, bool isAlt = false)
    {
        var grid = new Grid();
        for (int i = 0; i < cells.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var tb = new TextBlock
            {
                Text = cells[i],
                FontWeight = isHeader ? FontWeight.Bold : FontWeight.Normal,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 3),
            };
            Grid.SetColumn(tb, i);
            grid.Children.Add(tb);
        }
        return new Border
        {
            Background = isHeader ? SolidColorBrush.Parse("#E2E8F0") : (isAlt ? SolidColorBrush.Parse("#F8FAFC") : BrushSurface),
            BorderBrush = SolidColorBrush.Parse("#E2E8F0"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid,
        };
    }

    private async Task OpenConfigJsonAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Načíst konfiguraci JSON",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } }
        });
        if (files.Count == 0) return;
        try
        {
            string? path = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                _config = ConfigLoader.LoadFromFile(path);
                _selectedDoctorIdx = 0;
                SyncConfigToUi();
                ValidateCurrentConfig();
                SetStatus($"Načtena konfigurace: {Path.GetFileName(path)}");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Chyba načítání JSON: {ex.Message}");
        }
    }

    private async Task SaveConfigJsonAsync()
    {
        SyncUiToConfig();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Uložit konfiguraci JSON",
            SuggestedFileName = "hospital_config.json",
            DefaultExtension = "json",
        });
        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            ConfigLoader.SaveToFile(_config, path);
            SetStatus($"Konfigurace uložena do: {path}");
        }
    }

    private async Task ExportResultsHtmlAsync()
    {
        RefreshResultsFromEngine();
        if (_results.Count == 0) { SetStatus("Žádné rozpisy k exportu."); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportovat rozpisy do HTML",
            SuggestedFileName = "rozpisy_smen.html",
            DefaultExtension = "html",
        });
        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            ConfigLoader.ExportResultsToHtml(_config, _results, path);
            SetStatus($"HTML přehled exportován do: {path}");
        }
    }

    private async Task ExportResultsJsonAsync()
    {
        RefreshResultsFromEngine();
        if (_results.Count == 0) { SetStatus("Žádné rozpisy k exportu."); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportovat rozpisy do JSON",
            SuggestedFileName = "rozpisy_smen.json",
            DefaultExtension = "json",
        });
        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            ConfigLoader.ExportResultsToJson(_config, _results, path);
            SetStatus($"JSON výsledky exportovány do: {path}");
        }
    }

    private static int ParseInt(string? text, int fallback)
        => int.TryParse((text ?? "").Trim(), out int v) ? v : fallback;

    private static int? ParseNullableInt(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : (int.TryParse(text.Trim(), out int v) ? v : null);

    private void SetStatus(string message) => _statusBarText.Text = message;
}
