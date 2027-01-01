using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record PlanOption(string? Key, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class ScheduleMemberViewModel : ViewModelBase
{
    private readonly PlanTasks _tasks;
    private readonly Action _changed;
    public ScriptItemViewModel Project { get; }
    public IReadOnlyList<PlanOption> Options { get; }
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private PlanOption _option;

    /// <summary>Follow the card, or one of the places this project supports.</summary>
    public IReadOnlyList<PlanOption> TargetOptions { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FollowsCardTarget))] private PlanOption _target;
    public bool FollowsCardTarget => Target?.Key is null;
    public bool ShowTargets => Project.SupportsChildSession || Project.SupportsEmulator || !FollowsCardTarget;

    public ScheduleMemberViewModel(ScriptItemViewModel project, PlanTasks tasks, Action changed)
    {
        Project = project;
        _tasks = tasks;
        _changed = changed;
        _selected = tasks.Projects.TryGetValue(project.Id, out var key);
        var options = new List<PlanOption> { new(null, Loc.Get("Plan_Follow")) };
        options.AddRange(project.QueueTaskOptions.Where(o => o.MissingValue is null)
            .Select(o => new PlanOption(o.StateValue, o.Label)));
        _option = options.FirstOrDefault(o => o.Key == key) ?? new(key, Loc.Format("Scripts_MissingTask", key));
        if (!options.Contains(_option)) options.Add(_option);
        Options = options;

        var targetKey = tasks.Targets.GetValueOrDefault(project.Id);
        var targets = new List<PlanOption> { new(null, Loc.Get("Plan_FollowTarget")) };
        targets.AddRange(project.PlanTargetOptions);
        _target = targets.FirstOrDefault(o => string.Equals(o.Key, targetKey, StringComparison.OrdinalIgnoreCase))
            ?? new(targetKey, Loc.Format("Plan_TargetMissingLabel", PlanTarget.EmulatorKey(targetKey) ?? targetKey));
        if (!targets.Contains(_target)) targets.Add(_target);
        TargetOptions = targets;
    }

    partial void OnSelectedChanged(bool value)
    {
        if (value)
        {
            _tasks.Projects[Project.Id] = Option.Key;
            StoreTarget();
        }
        else _tasks.Remove(Project.Id);
        _changed();
    }

    partial void OnTargetChanged(PlanOption value)
    {
        if (!Selected || value is null) return;
        StoreTarget();
        _changed();
    }

    private void StoreTarget()
    {
        if (Target?.Key is { } key) _tasks.Targets[Project.Id] = key;
        else _tasks.Targets.Remove(Project.Id);
    }

    partial void OnOptionChanged(PlanOption value)
    {
        if (!Selected || value is null) return;
        _tasks.Projects[Project.Id] = value.Key;
        _changed();
    }
}

public sealed partial class PlanRowViewModel : ViewModelBase
{
    private readonly ScheduleGroupViewModel _owner;
    internal ScheduledRunTime? Clock { get; }
    internal PlanTasks Tasks { get; }
    public bool IsClock => Clock is not null;
    public ObservableCollection<ScheduleMemberViewModel> Members { get; } = [];
    public IEnumerable<ScheduleMemberViewModel> Chosen => Members.Where(m => m.Selected);
    public bool IsParallel => Tasks.Projects.Count > 1;
    public bool NoProjects => Members.Count == 0;
    public string ExecutionLabel => Chosen.SelectMany(m => m.Project.EmulatorKeysFor(m.Target?.Key))
        .GroupBy(key => key, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)
        ? Loc.Get("Plan_Shared") : Loc.Get("Plan_Parallel");
    public bool Empty => Tasks.Projects.Count == 0;
    public string StepLabel => Loc.Format("Plan_Step", _owner.Steps.IndexOf(this) + 1);
    public bool First => IsClock || _owner.Steps.IndexOf(this) == 0;
    public bool Last => _owner.Steps.IndexOf(this) == _owner.Steps.Count - 1;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private TimeSpan? _time;

    internal PlanRowViewModel(ScheduleGroupViewModel owner, PlanTasks tasks, ScheduledRunTime? clock = null)
    {
        _owner = owner;
        Tasks = tasks;
        Clock = clock;
        _enabled = clock?.Enabled ?? true;
        _time = clock?.TryGetTimeOfDay();
    }

    internal void Refresh(IEnumerable<ScriptItemViewModel> projects)
    {
        Members.Clear();
        foreach (var project in projects) Members.Add(new(project, Tasks, MembersChanged));
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(NoProjects));
        OnPropertyChanged(nameof(ExecutionLabel));
        OnPropertyChanged(nameof(Chosen));
        OnPropertyChanged(nameof(IsParallel));
        OnPropertyChanged(nameof(Empty));
    }

    private void MembersChanged()
    {
        NotifySelection();
        _owner.Edited(Clock);
    }

    internal void Renumber()
    {
        OnPropertyChanged(nameof(StepLabel));
        OnPropertyChanged(nameof(First));
        OnPropertyChanged(nameof(Last));
    }

    partial void OnEnabledChanged(bool value)
    {
        if (Clock is null) return;
        Clock.Enabled = value;
        _owner.Edited(Clock);
    }

    partial void OnTimeChanged(TimeSpan? value)
    {
        if (Clock is null) return;
        if (value is null) { Time = Clock.TryGetTimeOfDay(); return; }
        Clock.Time = ScheduledRunTime.FormatTime(value.Value);
        _owner.Edited(Clock);
    }

    [RelayCommand] private void Remove() => _owner.Remove(this);
    [RelayCommand] private void MoveUp() => _owner.Move(this, -1);
    [RelayCommand] private void MoveDown() => _owner.Move(this, 1);
}

public sealed partial class ScheduleGroupViewModel : ViewModelBase
{
    internal ScheduleGroup Model { get; }
    private readonly Action _changed;
    private IReadOnlyList<ScriptItemViewModel> _projects = [];
    public ObservableCollection<PlanRowViewModel> Times { get; } = [];
    public ObservableCollection<PlanRowViewModel> Steps { get; } = [];
    public ObservableCollection<PlanRowViewModel> Rows => IsTimeline ? Times : Steps;
    public bool IsTimeline => ModeIndex == 0;
    public string Help => Loc.Get(IsTimeline ? "Plan_TimelineHint" : "Plan_SequenceHint");
    public string AddLabel => Loc.Get(IsTimeline ? "Sched_AddTime" : "Plan_AddStep");
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Loc.Get("Sched_GroupPlaceholder") : Name;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))] private string _name;
    [ObservableProperty] private int _frequency;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows), nameof(IsTimeline), nameof(Help), nameof(AddLabel))]
    private int _modeIndex;

    public ScheduleGroupViewModel(ScheduleGroup model, Action changed)
    {
        Model = model;
        model.Upgrade();
        _changed = changed;
        _name = model.Name;
        _enabled = model.Enabled;
        _frequency = model.SkipCompleted ? 0 : 1;
        _modeIndex = model.Mode == PlanMode.Timeline ? 0 : 1;
        foreach (var time in model.Times.OrderBy(t => t.TryGetTimeOfDay()))
            Times.Add(new(this, time.Tasks, time));
        foreach (var step in model.Steps) Steps.Add(new(this, step));
    }

    // Manual runs use an independent sequence so the timer and its last-fired markers stay intact.
    public ScheduleGroup ManualRun(TimeSpan? time = null)
    {
        var run = new ScheduleGroup { Name = DisplayName, Mode = PlanMode.Sequence, SkipCompleted = false };
        if (!IsTimeline)
        {
            run.Steps = Model.Steps.Select(step => step.Clone()).ToList();
            return run;
        }

        if (time.HasValue) run.Name += $" · {ScheduledRunTime.FormatTime(time.Value)}";
        var slots = Model.Times.Where(t => t.Tasks.Projects.Count > 0 && t.TryGetTimeOfDay().HasValue &&
            (time.HasValue ? t.TryGetTimeOfDay() == time : t.Enabled))
            .GroupBy(t => t.Time).OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            var step = new PlanTasks();
            foreach (var (id, option, target) in slot.SelectMany(t => t.Tasks.Projects.Select(p =>
                (p.Key, p.Value, t.Tasks.Targets.GetValueOrDefault(p.Key)))))
            {
                if (step.Projects.TryGetValue(id, out var previous) &&
                    (previous != option || step.Targets.GetValueOrDefault(id) != target))
                {
                    run.Steps.Add(step);
                    step = new();
                }
                step.Projects[id] = option;
                if (target is not null) step.Targets[id] = target;
            }
            run.Steps.Add(step);
        }
        return run;
    }

    partial void OnNameChanged(string value)
    {
        Model.Name = value?.Trim() ?? string.Empty;
        _changed();
    }

    partial void OnFrequencyChanged(int value)
    {
        if (value < 0) return;
        Model.SkipCompleted = value == 0;
        _changed();
    }

    partial void OnEnabledChanged(bool value)
    {
        Model.Enabled = value;
        Edited();
    }

    partial void OnModeIndexChanged(int value)
    {
        if (value < 0) return;
        Model.Mode = IsTimeline ? PlanMode.Timeline : PlanMode.Sequence;
        (Model.Times, Model.InactiveTimes) = (Model.InactiveTimes, Model.Times);
        Times.Clear();
        foreach (var time in Model.Times.OrderBy(t => t.TryGetTimeOfDay()))
        {
            var row = new PlanRowViewModel(this, time.Tasks, time);
            row.Refresh(_projects);
            Times.Add(row);
        }
        if (Times.Count == 0) AddTime();
        if (!IsTimeline && Steps.Count == 0) AddStep();
        Edited();
    }

    internal void Edited(ScheduledRunTime? clock = null)
    {
        var now = ScheduledRunPlanner.FormatSlot(DateTime.Now);
        if (clock is null)
            foreach (var t in Model.Times) t.LastFiredSlot = now;
        else clock.LastFiredSlot = now;
        _changed();
    }

    public void RefreshMembers(IEnumerable<ScriptItemViewModel> projects)
    {
        _projects = projects.ToList();
        foreach (var row in Times.Concat(Steps)) row.Refresh(_projects);
        OnPropertyChanged(nameof(Help));
        OnPropertyChanged(nameof(AddLabel));
    }

    [RelayCommand]
    private void AddTime()
    {
        var next = Times.Count == 0 ? TimeSpan.FromHours(8) :
            TimeSpan.FromMinutes(((Times.Last().Time ?? TimeSpan.Zero).TotalMinutes + 60) % 1440);
        var time = new ScheduledRunTime { Enabled = false, Time = ScheduledRunTime.FormatTime(next) };
        var row = new PlanRowViewModel(this, time.Tasks, time);
        row.Refresh(_projects);
        Model.Times.Add(time);
        Times.Add(row);
        Edited(time);
    }

    [RelayCommand]
    private void AddRow()
    {
        if (IsTimeline) AddTime();
        else AddStep();
    }

    private void AddStep()
    {
        var tasks = new PlanTasks();
        Model.Steps.Add(tasks);
        var row = new PlanRowViewModel(this, tasks);
        row.Refresh(_projects);
        Steps.Add(row);
        Renumber();
        Edited();
    }

    internal void Move(PlanRowViewModel row, int offset)
    {
        int from = Steps.IndexOf(row), to = from + offset;
        if (from < 0 || to < 0 || to >= Steps.Count) return;
        Steps.Move(from, to);
        Model.Steps = Steps.Select(step => step.Tasks).ToList();
        Renumber();
        Edited();
    }

    internal void Remove(PlanRowViewModel row)
    {
        if (row.Clock is { } clock)
        {
            Model.Times.Remove(clock);
            Times.Remove(row);
        }
        else
        {
            Model.Steps.Remove(row.Tasks);
            Steps.Remove(row);
            Renumber();
        }
        Edited();
    }

    private void Renumber()
    {
        foreach (var step in Steps) step.Renumber();
    }
}
