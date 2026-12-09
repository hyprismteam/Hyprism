// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Hyprism.Desktop.Screens.News;

public sealed class NewsArticleItemsControl : ItemsControl
{
    public required ResourceDictionary BlockTemplates { get; set; }

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        var block = (NewsArticleBlockViewModel)item!;
        recycleKey = block.Kind switch
        {
            "paragraph" when block.IsStickerParagraph => "Article.sticker",
            "heading" => "Article.heading",
            "blockquote" => "Article.blockquote",
            "details" => "Article.details",
            "list-item" => block.IsBullet ? "Article.bullet" : "Article.numbered",
            "image" => "Article.image",
            "youtube" => "Article.youtube",
            "inline-code" or "code-block" => "Article.code-block",
            "divider" => "Article.divider",
            "caption" => "Article.caption",
            _ => "Article.paragraph"
        };
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => ((IDataTemplate)BlockTemplates[recycleKey!]!).Build(item)!;

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        var block = (NewsArticleBlockViewModel)item!;
        var inset = block.IsDivider ? 8 : 0;
        container.Margin = new Thickness(block.ListDepth * 28, inset, 0, block.SpacingAfter + inset);
    }
}
