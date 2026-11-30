using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using ClassExland.Features.Duty.Models;

namespace ClassExland.Features.Duty.Services;

/// <summary>
/// 值日设置页的自动保存器：监听全局开关、表格、活动与名单组的属性/集合变化。
/// 页面离开标签或设置窗口时再调用 Flush，确保最后一笔编辑落盘。
/// </summary>
public sealed class DutySettingsPersistence : IDisposable
{
    private readonly DutySettings _duty;
    private readonly ActivitySettings _activity;
    private readonly Action _save;
    private readonly HashSet<INotifyPropertyChanged> _observed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<INotifyCollectionChanged> _collections = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public DutySettingsPersistence(DutySettings duty, ActivitySettings activity, Action save)
    {
        _duty = duty;
        _activity = activity;
        _save = save;
        Rebind();
    }

    public void Flush()
    {
        if (_disposed) return;
        _save();
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        Rebind();
        _save();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;
        Rebind();
        _save();
    }

    private void Rebind()
    {
        foreach (var observable in _observed) observable.PropertyChanged -= OnPropertyChanged;
        foreach (var collection in _collections) collection.CollectionChanged -= OnCollectionChanged;
        _observed.Clear();
        _collections.Clear();

        Observe(_duty);
        Observe(_duty.Rotation);
        ObserveCollection(_duty.Plans);
        ObserveCollection(_duty.Holidays);
        ObserveCollection(_duty.Checks);

        Observe(_activity);
        ObserveCollection(_activity.Activities);
    }

    private void Observe(INotifyPropertyChanged observable)
    {
        if (!_observed.Add(observable)) return;
        observable.PropertyChanged += OnPropertyChanged;
    }

    private void ObserveCollection(INotifyCollectionChanged collection)
    {
        if (!_collections.Add(collection)) return;
        collection.CollectionChanged += OnCollectionChanged;
        foreach (var item in (IEnumerable)collection)
        {
            switch (item)
            {
                case DutyPlan plan:
                    Observe(plan);
                    ObserveCollection(plan.TimeSlots);
                    ObserveCollection(plan.Items);
                    break;
                case SpecialActivity activity:
                    Observe(activity);
                    ObserveCollection(activity.ReminderTimes);
                    ObserveCollection(activity.Groups);
                    break;
                case INotifyPropertyChanged child:
                    Observe(child);
                    break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var observable in _observed) observable.PropertyChanged -= OnPropertyChanged;
        foreach (var collection in _collections) collection.CollectionChanged -= OnCollectionChanged;
        _observed.Clear();
        _collections.Clear();
    }
}
