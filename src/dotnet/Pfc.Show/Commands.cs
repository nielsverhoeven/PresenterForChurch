// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Show;

/// <summary>Who issued a command.</summary>
public enum OriginKind { Operator, Remote, Api, System }

/// <summary>The origin of a command: the operator UI, a paired remote device, the REST API (Companion) or the system.</summary>
public readonly record struct CommandOrigin(OriginKind Kind, string? Id = null)
{
    /// <summary>The operator UI.</summary>
    public static CommandOrigin Operator => new(OriginKind.Operator);

    /// <summary>The system itself (start-up, tests).</summary>
    public static CommandOrigin System => new(OriginKind.System);

    /// <summary>A remote device with the given device id.</summary>
    public static CommandOrigin Remote(string deviceId) => new(OriginKind.Remote, deviceId);

    /// <summary>The REST API (e.g. Companion).</summary>
    public static CommandOrigin Api(string? clientId = null) => new(OriginKind.Api, clientId);
}

/// <summary>Layers that can be cleared.</summary>
public enum ClearLayer { Slide, LowerThird, Announcement, Message, All }

/// <summary>Base type of all commands handled by <see cref="ShowController.Execute"/>.</summary>
public abstract record ShowCommand;

/// <summary>Go to the next slide (the first of the next item after the last one). Conflict when <paramref name="ExpectedSeq"/> is set and stale.</summary>
public sealed record SlideNext(long? ExpectedSeq = null) : ShowCommand;

/// <summary>Go to the previous slide (the last of the previous item from the first one).</summary>
public sealed record SlidePrev(long? ExpectedSeq = null) : ShowCommand;

/// <summary>Put a given slide live.</summary>
public sealed record SlideGoto(string ItemId, int SlideIndex) : ShowCommand;

/// <summary>Put the first slide of an item live.</summary>
public sealed record ItemGoto(string ItemId) : ShowCommand;

/// <summary>Select an item in the grid without putting anything live.</summary>
public sealed record ItemSelect(string ItemId) : ShowCommand;

/// <summary>Jump to the first slide of a section (V1, R, B, ...) in the live item (or the selected item when nothing is live). Number 0 = first of the kind.</summary>
public sealed record SectionJump(SectionKind Kind, int Number = 0) : ShowCommand;

/// <summary>Set blank (black on all audience outputs) explicitly.</summary>
public sealed record OutputBlank(bool On) : ShowCommand;

/// <summary>Set the logo overlay explicitly.</summary>
public sealed record OutputLogo(bool On) : ShowCommand;

/// <summary>Clear a layer.</summary>
public sealed record OutputClear(ClearLayer Layer) : ShowCommand;

/// <summary>Show a lower third.</summary>
public sealed record LowerThirdShow(string Title, string? Subtitle = null) : ShowCommand;

/// <summary>Show an announcement (image and/or text).</summary>
public sealed record AnnouncementShow(string? ImagePath, string? Text = null) : ShowCommand;

/// <summary>Show a short message over everything.</summary>
public sealed record MessageShow(string Text) : ShowCommand;

/// <summary>Set the message for the stage output; empty text clears it.</summary>
public sealed record StageMessage(string Text) : ShowCommand;

/// <summary>Load a service. What is live stays on screen until someone navigates.</summary>
public sealed record ServiceLoad(CompiledService Service) : ShowCommand;

/// <summary>Replace the current service by an edited version. Never changes what is live.</summary>
public sealed record ServiceUpdate(CompiledService Service) : ShowCommand;

/// <summary>Put a slide in the preview (preview mode); selects its item.</summary>
public sealed record PreviewSelect(string ItemId, int SlideIndex) : ShowCommand;

/// <summary>Put the preview slide live.</summary>
public sealed record Take : ShowCommand;

/// <summary>Change behaviour options.</summary>
public sealed record OptionsSet(bool StopAtEndOfItem) : ShowCommand;

/// <summary>Outcome class of a command.</summary>
public enum CommandStatus
{
    /// <summary>The command changed the state.</summary>
    Ok,

    /// <summary>The command was valid but there was nothing to do (end of service, already in that state).</summary>
    Unchanged,

    /// <summary><c>ExpectedSeq</c> did not match the current state; nothing was changed.</summary>
    Conflict,

    /// <summary>The item, slide or section does not exist.</summary>
    NotFound,

    /// <summary>The command is not valid in this state or has invalid arguments.</summary>
    Invalid,
}

/// <summary>The result of <see cref="ShowController.Execute"/>.</summary>
/// <param name="Status">Outcome.</param>
/// <param name="Seq">Sequence number of the state after the command.</param>
/// <param name="Message">Short explanation for non-Ok results.</param>
public readonly record struct CommandResult(CommandStatus Status, long Seq, string? Message = null)
{
    /// <summary>True for <see cref="CommandStatus.Ok"/> and <see cref="CommandStatus.Unchanged"/>.</summary>
    public bool Succeeded => Status is CommandStatus.Ok or CommandStatus.Unchanged;
}

/// <summary>Behaviour options of the controller.</summary>
/// <param name="StopAtEndOfItem">When true, next stops at the last slide of an item and prev at the first.</param>
/// <param name="ThemeResolver">Resolves a theme id (null = default theme) to the theme as it is now. Called under the controller's lock when a slide goes live; it must be memory-only and fast. Null: no snapshot, the scene builder resolves themes itself.</param>
public sealed record ShowOptions(bool StopAtEndOfItem = false, Func<long?, Theme>? ThemeResolver = null);

/// <summary>Called (from a background thread, never from the cue path) when a song first goes live in a service.</summary>
public interface IShowUsageSink
{
    /// <summary>A song went live for the first time in the service.</summary>
    void SongWentLive(SongUsage usage);
}
