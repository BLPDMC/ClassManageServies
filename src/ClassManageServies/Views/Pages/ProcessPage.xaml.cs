using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClassManageServies.Models;
using ClassManageServies.ViewModels;

namespace ClassManageServies.Views.Pages;

public partial class ProcessPage : UserControl, IPage
{
    private const int LoadCap = 2000;
    private readonly ObservableCollection<TimelineRow> _rows = new();
    private readonly ObservableCollection<RuleRow> _rules = new();
    private readonly object _pendingLock = new();
    private readonly List<ProcessTimelineEvent> _pending = new();
    private readonly List<ProcessTimelineEvent> _all = new();

    private string _filter = "all";
    private string _search = "";
    private bool _loaded;
    private long _maxId;

    protected AppHost Host { get; }
    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;
    private void Toast(string message) => Host.ShowToast(message);

    public ProcessPage(AppHost host)
    {
        Host = host;
        InitializeComponent();
        TimelineList.ItemsSource = _rows;
        RulesList.ItemsSource = _rules;
        Host.Timeline.EventRecorded += OnTimelineEvent;
    }

    private void OnTimelineEvent(ProcessTimelineEvent ev)
    {
        lock (_pendingLock) _pending.Add(ev);
    }

    public void OnActivated()
    {
        LoadAll();
        LoadRules();
        _loaded = true;
        OnTick();
    }

    public void OnTick()
    {
        if (!IsVisible) return;

        List<ProcessTimelineEvent>? arrived = null;
        lock (_pendingLock)
        {
            if (_pending.Count > 0)
            {
                arrived = new List<ProcessTimelineEvent>(_pending);
                _pending.Clear();
            }
        }

        if (arrived is not null)
        {
            foreach (var ev in arrived)
            {
                if (ev.Id <= _maxId) continue;
                _maxId = ev.Id;
                _all.Insert(0, ev);
                if (Matches(ev))
                {
                    _rows.Insert(0, OverviewPage.ToRow(ev));
                    if (_rows.Count > LoadCap) _rows.RemoveAt(_rows.Count - 1);
                }
            }
            if (_all.Count > LoadCap)
                _all.RemoveRange(LoadCap, _all.Count - LoadCap);
            UpdateCounters();
        }
        else
        {
            TimelineTotal.Text = $"共 {Host.Timeline.TotalEvents} 条事件";
        }
    }

    private void LoadAll()
    {
        lock (_pendingLock) _pending.Clear();
        _all.Clear();
        _all.AddRange(Host.Timeline.GetTimeline(LoadCap));
        _maxId = _all.Count > 0 ? _all[0].Id : 0;
        Rebuild();
    }

    private void Rebuild()
    {
        _rows.Clear();
        foreach (var ev in _all)
        {
            if (Matches(ev)) _rows.Add(OverviewPage.ToRow(ev));
        }
        TimelineEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCounters();
    }

    private void UpdateCounters()
    {
        TimelineTotal.Text = $"共 {Host.Timeline.TotalEvents} 条事件";
        TimelineShown.Text = $"显示 {_rows.Count} / 最近 {_all.Count} 条";
    }

    private bool Matches(ProcessTimelineEvent ev)
    {
        if (_filter != "all" && !string.Equals(ev.EventType.ToString(), _filter, StringComparison.Ordinal))
            return false;
        if (_search.Length == 0) return true;
        return ev.ProcessName.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || ev.Pid.ToString().Contains(_search, StringComparison.Ordinal);
    }

    private void OnFilterChecked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        if (sender is RadioButton { Tag: string tag })
        {
            _filter = tag;
            Rebuild();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        var text = SearchBox.Text ?? "";
        SearchPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_loaded) return;
        var trimmed = text.Trim();
        if (trimmed == _search) return;
        _search = trimmed;
        Rebuild();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        LoadAll();
        Toast("已刷新");
    }

    // ---------- 受保护进程规则 ----------

    private void LoadRules()
    {
        _rules.Clear();
        foreach (var r in Host.Timeline.GetRules())
            _rules.Add(new RuleRow { ProcessName = r.ProcessName, Protect = r.Protect });
        RulesEmpty.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveRules()
    {
        try
        {
            var list = _rules.Select(r => new ProcessWatchRule { ProcessName = r.ProcessName, Protect = r.Protect }).ToList();
            Host.Timeline.SaveRules(list);
            Toast("设置已保存并生效");
        }
        catch (Exception ex)
        {
            Toast("保存失败：" + ex.Message);
        }
    }

    private void OnRuleToggle(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        if (sender is FrameworkElement { DataContext: RuleRow row })
        {
            // 双向绑定已更新 row.Protect，这里落盘
            if (sender is CheckBox cb) row.Protect = cb.IsChecked == true;
            SaveRules();
        }
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RuleRow row })
        {
            _rules.Remove(row);
            RulesEmpty.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveRules();
        }
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e) => AddRule();

    private void OnNewRuleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddRule();
            e.Handled = true;
        }
    }

    private void AddRule()
    {
        var name = (NewRuleName.Text ?? "").Trim();
        if (name.Length == 0)
        {
            Toast("请输入进程名");
            NewRuleName.Focus();
            return;
        }
        if (name.Length > 64)
        {
            Toast("进程名过长（最多 64 个字符）");
            return;
        }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Toast("进程名包含非法字符");
            return;
        }
        if (_rules.Any(r => string.Equals(r.ProcessName, name, StringComparison.OrdinalIgnoreCase)))
        {
            Toast("该进程已在列表中");
            return;
        }
        _rules.Add(new RuleRow { ProcessName = name, Protect = true });
        RulesEmpty.Visibility = Visibility.Collapsed;
        NewRuleName.Text = "";
        SaveRules();
    }
}
