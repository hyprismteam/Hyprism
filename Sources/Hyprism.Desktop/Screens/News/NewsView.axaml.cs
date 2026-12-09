// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Hyprism.Desktop.Controls;

namespace Hyprism.Desktop.Screens.News;

public sealed partial class NewsView : UserControl
{
    private const double WideNewsLayoutThreshold = 1180;

    private readonly AdaptiveMasterDetailHost _layoutHost;
    private readonly Transitions? _wideArticleTransitions;
    private INotifyPropertyChanged? _observedViewModel;
    private int _wideArticleTransitionVersion;

    public NewsView()
    {
        InitializeComponent();
        _wideArticleTransitions = WideArticleHost.Transitions;
        _layoutHost = new AdaptiveMasterDetailHost(
            CompactNewsShell,
            CompactNewsFeedBackground,
            CompactArticleHost,
            compactBreakpoint: WideNewsLayoutThreshold);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _observedViewModel = DataContext as INotifyPropertyChanged;
        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged += OnViewModelPropertyChanged;

        UpdateNewsLayout(Bounds.Width);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not NewsViewModel viewModel)
            return;

        if (e.PropertyName == nameof(NewsViewModel.SelectedNewsItem) &&
            viewModel.SelectedNewsItem is not null)
        {
            _layoutHost.RememberDetail();
            if (_layoutHost.IsCompact)
            {
                _layoutHost.OpenDetail();
                viewModel.CompactPageTransition = _layoutHost.DetailTransition;
            }
        }

        if (e.PropertyName == nameof(NewsViewModel.IsCompactNewsArticleClosing) &&
            viewModel.IsCompactNewsArticleClosing &&
            _layoutHost.IsCompact)
        {
            _layoutHost.TryCloseDetail();
            viewModel.CompactPageTransition = _layoutHost.DetailTransition;
        }

        if (e.PropertyName != nameof(NewsViewModel.SelectedNewsArticle) ||
            viewModel.SelectedNewsArticle is null || !viewModel.IsWideNewsLayout)
        {
            return;
        }

        var transitionVersion = ++_wideArticleTransitionVersion;
        WideArticleHost.Transitions = null;
        WideArticleHost.Opacity = 0;

        Dispatcher.UIThread.Post(() =>
        {
            if (transitionVersion != _wideArticleTransitionVersion)
                return;

            WideArticleHost.Transitions = _wideArticleTransitions;
            WideArticleHost.Opacity = 1;
        }, DispatcherPriority.Background);
    }

    private void OnNewsResponsiveSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateNewsLayout(e.NewSize.Width);
    }

    private void OnArticleBlockPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (DataContext is NewsViewModel viewModel && e.Container.DataContext is NewsArticleBlockViewModel block)
            viewModel.RequestArticleBlockImages(block);
    }

    private void UpdateNewsLayout(double width)
    {
        if (width <= 0 || DataContext is not NewsViewModel viewModel)
            return;

        _layoutHost.Update(width, hasMaster: true);
        viewModel.IsWideNewsLayout = !_layoutHost.IsCompact;
        if (viewModel.SelectedNewsItem is not null &&
            _layoutHost.IsCompact &&
            !viewModel.IsCompactNewsArticleClosing &&
            !_layoutHost.IsDetailOpen)
        {
            _layoutHost.OpenDetail();
        }
    }

    private async void OnCompactNewsBackClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not NewsViewModel viewModel)
            return;

        await viewModel.CloseNewsArticleCommand.ExecuteAsync(null);
    }
}
