// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Ai;

public sealed partial class DesktopTools
{
    private static readonly CommandOrigin Ai = CommandOrigin.Api("ai");

    /// <summary>Next.</summary>
    [McpServerTool(Name = "desktop_show_next", Title = "Show the next slide", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("LIVE: shows the next slide on the screens.")]
    public StatusInfo ShowNext(
        [Description("The seq from the last status. When something changed since, nothing happens and you are told.")] long? expectedSeq = null) => Live(new SlideNext(expectedSeq));

    /// <summary>Previous.</summary>
    [McpServerTool(Name = "desktop_show_previous", Title = "Show the previous slide", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("LIVE: shows the previous slide on the screens.")]
    public StatusInfo ShowPrevious(
        [Description("The seq from the last status. When something changed since, nothing happens and you are told.")] long? expectedSeq = null) => Live(new SlidePrev(expectedSeq));

    /// <summary>A slide.</summary>
    [McpServerTool(Name = "desktop_show_slide", Title = "Show a slide", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows a slide of the open service on the screens.")]
    public StatusInfo ShowSlide(
        [Description("Id of the item from desktop_get_service.")] string itemId,
        [Description("Number of the slide within the item, counted from 1.")] int slideNumber = 1) => Live(new SlideGoto(itemId, slideNumber - 1));

    /// <summary>Blank.</summary>
    [McpServerTool(Name = "desktop_set_blank", Title = "Make the screens black", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: makes the screens black, or shows the slide again.")]
    public StatusInfo SetBlank([Description("True for black, false to show the slide again.")] bool on) => Live(new OutputBlank(on));

    /// <summary>Logo.</summary>
    [McpServerTool(Name = "desktop_set_logo", Title = "Show the logo", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows the logo on the screens, or takes it away again.")]
    public StatusInfo SetLogo([Description("True to show it, false to take it away.")] bool on) => Live(new OutputLogo(on));

    /// <summary>Clear.</summary>
    [McpServerTool(Name = "desktop_clear_layer", Title = "Clear the screens", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: takes something off the screens: the slide, the lower third, the announcement, the message, or all of it.")]
    public StatusInfo Clear([Description("What to take away.")] ClearLayer layer) => Live(new OutputClear(layer));

    /// <summary>Lower third.</summary>
    [McpServerTool(Name = "desktop_show_lower_third", Title = "Show a name in the picture", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows a lower third, such as the name and role of a speaker. Take it away with desktop_clear_layer.")]
    public StatusInfo ShowLowerThird(
        [Description("First line, such as a name.")] string title,
        [Description("Second line, such as a role.")] string? subtitle = null) => Live(new LowerThirdShow(Required(title, "title"), Text(subtitle)));

    /// <summary>Announcement.</summary>
    [McpServerTool(Name = "desktop_show_announcement", Title = "Show an announcement", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows an announcement with text, a picture, or both. Take it away with desktop_clear_layer.")]
    public StatusInfo ShowAnnouncement(
        [Description("The text.")] string? text = null,
        [Description("Full path of a PNG, JPEG or WebP file on this computer.")] string? imagePath = null)
    {
        GuardLive();
        return string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imagePath)
            ? throw new McpException("Give a text or an imagePath.")
            : Live(new AnnouncementShow(string.IsNullOrWhiteSpace(imagePath) ? null : ImageFile(imagePath), Text(text)));
    }

    /// <summary>Message.</summary>
    [McpServerTool(Name = "desktop_show_message", Title = "Show a message on the screens", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows a short message over everything, such as a call to a car owner. Take it away with desktop_clear_layer.")]
    public StatusInfo ShowMessage([Description("The message.")] string text) => Live(new MessageShow(Required(text, "text")));

    /// <summary>Stage message.</summary>
    [McpServerTool(Name = "desktop_set_stage_message", Title = "Send a message to the stage", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("LIVE: shows a message on the stage screen only, for the people on stage. An empty text takes it away.")]
    public StatusInfo SetStageMessage([Description("The message, or empty.")] string text = "") => Live(new StageMessage(text.Trim()));

    private void GuardLive()
    {
        if (!_liveControl())
        {
            throw new McpException(
                $"The operator has not allowed AI tools to change what is on the screens. The user can switch on {LiveSetting}. Nothing was changed.");
        }
    }

    private StatusInfo Live(ShowCommand command)
    {
        GuardLive();
        CommandResult result = _host.Show.Execute(command, Ai);
        return result.Status switch
        {
            CommandStatus.Ok or CommandStatus.Unchanged => Status(),
            CommandStatus.Conflict => throw new McpException("The screens were changed by somebody else in the meantime, so nothing was done. Look with desktop_get_status."),
            CommandStatus.NotFound => throw new McpException("The open service has no such item or slide. Look it up with desktop_get_service and includeSlides."),
            _ => throw new McpException("This is not possible now" + (result.Message is { Length: > 0 } m ? ": " + m : ".")),
        };
    }
}
