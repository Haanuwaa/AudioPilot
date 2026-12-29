using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineTriggerDraftViewModel
{
    private RoutineDeviceActivity _selectedActivity = RoutineEditorViewModel.AnyMicrophone;

    public bool IsDeviceActivityTriggerSelected => SelectedTriggerMode == "Audio device activity";
    public bool IsObsTriggerSelected => SelectedTriggerMode == "OBS Studio";
    public bool IsPowerSourceTriggerSelected => SelectedTriggerMode == "Power source";
    public IReadOnlyList<RoutineDeviceActivity> ActivityChoices => _owner.ActivityChoices;
    public static IReadOnlyList<string> PowerSourceOptions { get; } = ["Power source changed", "Plugged in", "On battery"];

    public bool ShowStreamReleaseDelay => RoutineTrigger.SupportsReleaseDelay(TriggerKind, ApplicationTriggerMode, ShowSignalTiming);

    public static IReadOnlyList<int> ReleaseDelayChoices => RoutineTrigger.ReleaseDelayChoices;

    public int ReleaseDelaySeconds
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public RoutineDeviceActivity SelectedActivity
    {
        get => _selectedActivity;
        set
        {
            if (_updatingDeviceChoices || value == null || value == _selectedActivity) return;
            _selectedActivity = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public static IReadOnlyList<ObsActivity> ObsActivities { get; } = Enum.GetValues<ObsActivity>();

    public ObsActivity? SelectedObsActivity
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    } = ObsActivity.Streaming;

    public int PowerSourceIndex
    {
        get;
        set
        {
            if (value < 0 || value >= PowerSourceOptions.Count || field == value) return;
            field = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public bool IsScheduleRange
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsStateful));
        }
    }

    public TimeOnly ScheduleEnd
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ClearErrorIfSet();
            NotifyScheduleEnd();
            OnPropertyChanged();
        }
    } = new(13, 0);

    public bool EndsNextDay => ScheduleEnd < ScheduleTime;

    public int EndHourIndex
    {
        get => Is24HourFormat ? ScheduleEnd.Hour : ScheduleEnd.Hour % 12;
        set
        {
            if (value < 0 || value >= (Is24HourFormat ? 24 : 12) || EndHourIndex == value) return;
            ScheduleEnd = new(Is24HourFormat ? value : value + (12 * EndAmPmIndex), ScheduleEnd.Minute);
        }
    }

    public int EndMinuteIndex
    {
        get => ScheduleEnd.Minute;
        set
        {
            if (value is < 0 or > 59 || EndMinuteIndex == value) return;
            ScheduleEnd = new(ScheduleEnd.Hour, value);
        }
    }

    public int EndAmPmIndex
    {
        get => ScheduleEnd.Hour / 12;
        set
        {
            if (value is < 0 or > 1 || EndAmPmIndex == value) return;
            ScheduleEnd = ScheduleEnd.AddHours(12);
        }
    }

    private void NotifyScheduleEnd()
    {
        OnPropertyChanged(nameof(EndHourIndex));
        OnPropertyChanged(nameof(EndMinuteIndex));
        OnPropertyChanged(nameof(EndAmPmIndex));
        OnPropertyChanged(nameof(EndsNextDay));
    }
}
