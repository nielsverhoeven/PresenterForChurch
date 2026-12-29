// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain.ThemeEditing;

namespace Pfc.Domain.Tests;

public class ThemeDraftTests
{
    private static ThemeDraft Titled() => new(ThemeTemplates.All.Single(t => t.Key == "PresentationTitleText").Theme);

    [Fact]
    public void A_theme_without_blocks_gets_them_with_the_first_change_to_the_layout()
    {
        var draft = new ThemeDraft(Theme.Default) { Name = "Look", MaxLines = 2 };
        draft.SetColor(ThemeColor.Background, "#101010");
        Assert.Null(draft.Theme.Blocks);
        Assert.Equal("text", draft.SelectedId);

        draft.X = 200;
        Assert.Equal((200d, 200d), (draft.Theme.Blocks![0].X, draft.Theme.Margins.Left));
    }

    [Fact]
    public void Changes_of_one_property_are_one_step_and_undo_and_redo_go_back_and_forth()
    {
        var draft = new ThemeDraft(Theme.Default);
        draft.FontSize = 80;
        draft.FontSize = 81;
        draft.Bold = true;
        draft.Bold = false;
        Assert.True(draft.IsDirty);
        draft.Undo();
        draft.Undo();
        Assert.Equal((81d, false), (draft.FontSize, draft.Bold));
        draft.Undo();
        Assert.False(draft.IsDirty);
        Assert.False(draft.CanUndo);
        draft.Redo();
        Assert.Equal(81, draft.FontSize);
        draft.Undo();
        draft.Name = "Other";
        Assert.False(draft.CanRedo);
    }

    [Fact]
    public void A_drag_is_one_step_and_a_cancelled_one_leaves_nothing()
    {
        ThemeDraft draft = Titled();
        double x = draft.X;
        draft.BeginDrag();
        draft.DragTo(new BlockRect(10, 10, 100, 100));
        draft.DragTo(new BlockRect(20, 20, 100, 100));
        draft.EndDrag(cancelled: true);
        Assert.Equal((x, false, false), (draft.X, draft.CanUndo, draft.CanRedo));

        draft.BeginDrag();
        draft.DragTo(new BlockRect(10, 10, 100, 100));
        draft.DragTo(new BlockRect(20, 20, 100, 100));
        draft.EndDrag(cancelled: false);
        draft.Undo();
        Assert.Equal((x, false), (draft.X, draft.CanUndo));
    }

    [Fact]
    public void Blocks_are_added_copied_reordered_and_removed()
    {
        ThemeDraft draft = Titled();
        int count = draft.CurrentBlocks.Count;
        int selections = 0;
        draft.BlockSelected += () => selections++;
        draft.AddBlock(ThemeBlockContent.FixedText, "Welcome");
        string added = draft.SelectedId!;
        Assert.Equal(("Welcome", added), (draft.FixedText, draft.CurrentBlocks[^1].Id));
        draft.DuplicateBlock();
        Assert.Equal((count + 2, "Welcome"), (draft.CurrentBlocks.Count, draft.FixedText));
        Assert.NotEqual(added, draft.SelectedId);
        draft.Reorder(-1);
        Assert.Equal(added, draft.CurrentBlocks[^1].Id);
        draft.Reorder(-100);
        draft.DeleteBlock();
        Assert.Equal(count + 1, draft.CurrentBlocks.Count);
        Assert.Equal(3, selections);

        for (int i = 0; i < ThemeLayout.MaxBlocks; i++)
        {
            draft.AddBlock(ThemeBlockContent.Shape);
        }

        Assert.Equal(ThemeLayout.MaxBlocks, draft.CurrentBlocks.Count);
        Assert.True(ThemeLayout.AreValid(draft.Theme.Blocks));
    }

    [Fact]
    public void Numbers_stay_within_their_bounds()
    {
        ThemeDraft draft = Titled();
        (draft.X, draft.Width, draft.FontSize, draft.LineSpacing, draft.OpacityPercent) = (99999, -5, 1, 100, 250);
        Assert.Equal((1920d, 4d, 8d, 3d, 100d), (draft.X, draft.Width, draft.FontSize, draft.LineSpacing, draft.OpacityPercent));
        (draft.X, draft.FontSize, draft.MaxLines) = (double.NaN, double.PositiveInfinity, double.NaN);
        Assert.Equal((1920d, 8d, 0d), (draft.X, draft.FontSize, draft.MaxLines));
        draft.Nudge(double.NaN, 1);
        Assert.True(ThemeLayout.AreValid(draft.Theme.Blocks));
    }

    [Fact]
    public void A_colour_reaches_the_theme_once_it_is_one()
    {
        ThemeDraft draft = Titled();
        string before = draft.Style.Color;
        draft.SetColor(ThemeColor.Text, "#12");
        Assert.Equal(("#12", before, 1), (draft.ColorText(ThemeColor.Text), draft.Style.Color, draft.InvalidColors.Count));
        draft.SetColor(ThemeColor.Text, "#abc");
        Assert.Equal(("#aabbcc", 0), (draft.Style.Color, draft.InvalidColors.Count));
        draft.SetColor(ThemeColor.Text, "red");
        draft.SelectBlock("title");
        Assert.Empty(draft.InvalidColors);
    }

    [Fact]
    public void The_layout_for_title_slides_is_edited_on_its_own()
    {
        var draft = new ThemeDraft(ThemeTemplates.For(ThemeKind.General)[0].Theme);
        draft.EditingTitle = true;
        Assert.False(draft.EditingTitle);
        draft.HasTitleLayout = true;
        Assert.True(draft.EditingTitle);
        IReadOnlyList<ThemeBlock> content = draft.Theme.Blocks!;
        draft.SelectBlock(draft.CurrentBlocks.First(b => b.Content == ThemeBlockContent.Title).Id);
        draft.Y = 50;
        Assert.Equal(content, draft.Theme.Blocks!);
        Assert.Contains(draft.Theme.TitleBlocks!, b => b.Y == 50);
        Assert.Null(draft.CurrentLayout.TitleBlocks);
        draft.HasTitleLayout = false;
        Assert.False(draft.EditingTitle);
        Assert.Contains(draft.CurrentBlocks, b => b.Id == draft.SelectedId);
        draft.Undo();
        Assert.True(draft.EditingTitle);
    }

    [Fact]
    public void What_changed_while_saving_stays_and_blocks_that_were_stored_never_go()
    {
        var draft = new ThemeDraft(Theme.Default);
        draft.X = 200;
        draft.Load(draft.ToSave, keepUndo: true);
        Assert.False(draft.IsDirty);
        Assert.True(draft.CanUndo);
        draft.Undo();
        Assert.Null(draft.Theme.Blocks);
        Assert.NotNull(draft.ToSave.Blocks);

        Theme sent = draft.ToSave;
        draft.Name = "Later";
        draft.Rebase(sent with { Id = 7 });
        Assert.Equal(("Later", 7L, true), (draft.Name, draft.Theme.Id, draft.IsDirty));
    }

    [Fact]
    public void A_block_shows_a_file_or_a_central_picture()
    {
        var draft = new ThemeDraft(Theme.Default);
        draft.AddBlock(ThemeBlockContent.Picture);
        var media = Guid.NewGuid();
        draft.PicturePath = "/a.png";
        draft.PictureMediaId = media;
        Assert.Equal((media, (string?)null), (draft.PictureMediaId!.Value, draft.PicturePath));
        draft.PicturePath = " ";
        Assert.Equal(media, draft.PictureMediaId);
        draft.PicturePath = "/b.png";
        Assert.Null(draft.PictureMediaId);
    }

    [Theory]
    [InlineData(ThemeKind.Song)]
    [InlineData(ThemeKind.Bible)]
    [InlineData(ThemeKind.Presentation)]
    [InlineData(ThemeKind.General)]
    public void The_sample_has_something_for_every_block_of_the_templates(ThemeKind kind)
    {
        var texts = new ThemeSampleTexts
        {
            Title = "Title", Subtitle = "Subtitle", Text = "One\nTwo", Footer = "Footer", Reference = "Book 1:2-3", Translation = "Translation",
            VerseA = "First.", VerseB = "Second.", Author = "Author", Copyright = "Copyright",
        };
        foreach (Theme theme in ThemeTemplates.For(kind).Select(t => t.Theme))
        {
            Assert.Equal(theme.Blocks!.Count, ThemeLayout.Resolve(theme with { TitleBlocks = null }, ThemeSample.For(theme, texts)).Count);
            Assert.True(ThemeSample.For(theme, texts, longText: true).Text.Length >= ThemeSample.For(theme, texts).Text.Length);
            if (theme.TitleBlocks is { } title)
            {
                Assert.Equal(title.Count, ThemeLayout.Resolve(theme, ThemeSample.For(theme, texts, titleSlide: true)).Count);
            }
        }
    }

    [Fact]
    public void What_was_typed_in_a_colour_field_goes_with_the_field()
    {
        var draft = new ThemeDraft(ThemeTemplates.For(ThemeKind.Song)[0].Theme) { HasFill = true };
        draft.SetColor(ThemeColor.Fill, "blue");
        Assert.Single(draft.InvalidColors);
        draft.HasFill = false;
        Assert.Empty(draft.InvalidColors);

        draft.HasFill = true;
        draft.SetColor(ThemeColor.Fill, "#112233");
        draft.HasFill = false;
        draft.HasFill = true;
        Assert.Equal(draft.ColorOf(ThemeColor.Fill), draft.ColorText(ThemeColor.Fill));
        draft.SetColor(ThemeColor.Fill, "#112233");
        Assert.Equal("#112233", draft.ColorOf(ThemeColor.Fill));
    }

    [Fact]
    public void Two_blocks_with_one_id_are_no_layout()
    {
        ThemeBlock block = ThemeTemplates.NewBlock(ThemeBlockContent.Text);
        Assert.True(ThemeLayout.AreValid([block]));
        Assert.False(ThemeLayout.AreValid([block, block with { X = 5 }]));
    }
}
