// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;

namespace Pfc.Central.Services;

/// <summary>The service that is being edited, as mutable lists. Entry ids never change by editing or reordering.</summary>
public sealed class ServiceEditState
{
    private readonly List<ServiceEntry> _entries = [];
    private readonly List<ServicePerson> _people = [];

    public string Name { get; set; } = string.Empty;

    public DateOnly Date { get; set; }

    public TimeOnly? StartTime { get; set; }

    public ServiceStatus Status { get; set; }

    public Guid? DefaultThemeId { get; set; }

    public string? Notes { get; set; }

    public IReadOnlyList<ServiceEntry> Entries => _entries;

    public IReadOnlyList<ServicePerson> People => _people;

    public static ServiceEditState From(ServicePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var state = new ServiceEditState
        {
            Name = payload.Name,
            Date = payload.Date,
            StartTime = payload.StartTime,
            Status = payload.Status,
            DefaultThemeId = payload.DefaultThemeId,
            Notes = payload.Notes,
        };
        state._entries.AddRange(payload.Entries);
        state._people.AddRange(payload.People);
        return state;
    }

    /// <summary>A snapshot: later editing does not change it.</summary>
    public ServicePayload ToPayload() => new()
    {
        Name = Name,
        Date = Date,
        StartTime = StartTime,
        Status = Status,
        DefaultThemeId = DefaultThemeId,
        Notes = string.IsNullOrEmpty(Notes) ? null : Notes,
        People = [.. _people],
        Entries = [.. _entries],
    };

    /// <summary>A copy for another day: new entry ids, draft, on the next same weekday after <paramref name="today"/>.</summary>
    public static ServicePayload Duplicate(ServicePayload source, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source with
        {
            Date = NextWeekday(today, source.Date.DayOfWeek),
            Status = ServiceStatus.Draft,
            People = [.. source.People],
            Entries = [.. source.Entries.Select(e => e with { Id = Guid.NewGuid().ToString("N"), Slides = [.. e.Slides] })],
        };
    }

    /// <summary>The first day after <paramref name="after"/> that falls on <paramref name="day"/>.</summary>
    public static DateOnly NextWeekday(DateOnly after, DayOfWeek day)
    {
        DateOnly date = after.AddDays(1);
        while (date.DayOfWeek != day)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    public void Add(ServiceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
    }

    public void Remove(string entryId) => _entries.RemoveAll(e => e.Id == entryId);

    /// <summary>Replaces an entry by what <paramref name="change"/> makes of it; the id is kept. Unknown ids do nothing.</summary>
    public void Update(string entryId, Func<ServiceEntry, ServiceEntry> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        int index = IndexOf(entryId);
        if (index >= 0)
        {
            _entries[index] = change(_entries[index]) with { Id = entryId };
        }
    }

    /// <summary>One place up (-1) or down (+1).</summary>
    public void Move(string entryId, int by)
    {
        int index = IndexOf(entryId);
        if (index >= 0)
        {
            MoveItem(_entries, index, index + by);
        }
    }

    /// <summary>Puts an entry at the place of another one (drag and drop).</summary>
    public void MoveTo(string entryId, string targetId)
    {
        int from = IndexOf(entryId);
        int to = IndexOf(targetId);
        if (from >= 0 && to >= 0)
        {
            MoveItem(_entries, from, to);
        }
    }

    public void AddPerson(string role = "", string name = "") => _people.Add(new ServicePerson(role, name));

    public void UpdatePerson(int index, string? role = null, string? name = null)
    {
        if (index >= 0 && index < _people.Count)
        {
            _people[index] = new ServicePerson(role ?? _people[index].Role, name ?? _people[index].Name);
        }
    }

    public void RemovePerson(int index)
    {
        if (index >= 0 && index < _people.Count)
        {
            _people.RemoveAt(index);
        }
    }

    public void MovePerson(int index, int by)
    {
        if (index >= 0 && index < _people.Count)
        {
            MoveItem(_people, index, index + by);
        }
    }

    private int IndexOf(string entryId) => _entries.FindIndex(e => e.Id == entryId);

    private static void MoveItem<T>(List<T> list, int from, int to)
    {
        if (to < 0 || to >= list.Count || to == from)
        {
            return;
        }

        T item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
    }
}
