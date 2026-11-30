using Exoplanetes.Launcher.Host;
using Exoplanetes.Launcher.Native;
using Exoplanetes.Launcher.Rendering;
using Microsoft.CommandPalette.Extensions;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;
using ICommand = Microsoft.CommandPalette.Extensions.ICommand;
using WindowActivatedEventArgs = Microsoft.UI.Xaml.WindowActivatedEventArgs;

namespace Exoplanetes.Launcher;

/// <summary>
/// A Command Palette-style window that drives the Exoplanetes pages directly: search box,
/// results list with icons and tags, details card, command bar and the More (Ctrl+K) menu.
/// Pages, commands and forms are the same objects Command Palette uses.
/// </summary>
public sealed partial class MainWindow : Window
{
    // CmdPal's MainWindow size (800 x 480 DIPs).
    private const int WindowWidth = 800;
    private const int WindowHeight = 480;

    private readonly ICommandProvider _provider;
    private readonly ICommandItem _topLevel;
    private readonly LauncherSettings _settings;
    private readonly List<PageFrame> _stack = [];
    private readonly DispatcherQueueTimer _toastTimer;
    private readonly object _workLock = new();
    private Task _work = Task.CompletedTask;
    private List<ListRow> _rows = [];
    private List<ContextEntry> _contextAll = [];
    private IStatusMessage? _currentStatus;
    private ICommandContextItem? _settingsCommand;
    private int _fetchVersion;
    private int _runningCommands;
    private bool _dialogOpen;
    private bool _suppressSearchEvent;
    private bool _selectFirstOnRefresh = true;
    private bool _exiting;
    private ICommandItem? _emptyContent;

    internal MainWindow(ICommandProvider provider, ICommandItem topLevel, LauncherHost host, LauncherSettings settings)
    {
        _provider = provider;
        _topLevel = topLevel;
        _settings = settings;
        InitializeComponent();

        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConfigureWindow();

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromSeconds(3);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => ClearToast();

        host.StatusShown += message => DispatcherQueue.TryEnqueue(() => ShowStatus(message));
        host.StatusHidden += message => DispatcherQueue.TryEnqueue(() => HideStatus(message));

        RootGrid.PreviewKeyDown += OnRootPreviewKeyDown;
        Activated += OnActivated;

        RootIcon.Icon = Safe.Obj(() => _provider.Icon) ?? Safe.Obj(() => _topLevel.Icon);
        _settingsCommand = (Safe.Obj(() => _topLevel.MoreCommands) ?? [])
            .OfType<ICommandContextItem>()
            .FirstOrDefault(c => Safe.Str(() => c.Title).Contains("Settings", StringComparison.OrdinalIgnoreCase)
                || Safe.Str(() => c.Command?.Name).Contains("Settings", StringComparison.OrdinalIgnoreCase));

        if (_topLevel.Command is IPage home)
        {
            PushPage(home);
        }
    }

    internal nint Hwnd { get; }

    private PageFrame Frame => _stack[^1];

    private bool IsHome => _stack.Count <= 1;

    // ---------------------------------------------------------------- window

    private void ConfigureWindow()
    {
        Title = "Exoplanetes";
        SystemBackdrop = new CmdPalAcrylicBackdrop();

        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        NativeMethods.StyleFrame(Hwnd, IconLoader.IsDarkTheme);

        var scale = NativeMethods.GetDpiForWindow(Hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(WindowWidth * scale), (int)(WindowHeight * scale)));

        AppWindow.Closing += (_, e) =>
        {
            if (!_exiting)
            {
                e.Cancel = true;
                HideLauncher();
            }
        };
    }

    /// <summary>
    /// Follows a Windows light/dark switch while running: XAML theme, title-bar frame, acrylic tint and the
    /// light/dark variants of icons (list rows and details are rebuilt).
    /// </summary>
    internal void ApplyTheme(bool dark)
    {
        IconLoader.IsDarkTheme = dark;
        RootGrid.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        NativeMethods.StyleFrame(Hwnd, dark);
        SystemBackdrop = new CmdPalAcrylicBackdrop();

        var rootIcon = RootIcon.Icon;
        RootIcon.Icon = null;
        RootIcon.Icon = rootIcon;
        if (_stack.Count > 0)
        {
            LoadCurrent();
        }
    }

    internal void CloseForExit()
    {
        _exiting = true;
        try
        {
            Close();
        }
        catch (Exception)
        {
        }
    }

    public void ShowLauncher()
    {
        if (!AppWindow.IsVisible)
        {
            PositionOnActiveMonitor();
        }

        AppWindow.Show(true);
        Activate();
        NativeMethods.SetForegroundWindow(Hwnd);
        FocusSearch(selectAll: true);
    }

    public void HideLauncher()
    {
        MoreFlyout.Hide();
        AppWindow.Hide();
    }

    public void ToggleLauncher()
    {
        if (AppWindow.IsVisible && _isActive)
        {
            HideLauncher();
        }
        else
        {
            ShowLauncher();
        }
    }

    private bool _isActive;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        _isActive = args.WindowActivationState != WindowActivationState.Deactivated;

        // Stay open while a command is running (folder / file pickers, confirmations).
        if (!_isActive && _settings.HideWhenFocusLost && _runningCommands == 0 && !_dialogOpen && AppWindow.IsVisible)
        {
            HideLauncher();
        }
    }

    private void PositionOnActiveMonitor()
    {
        NativeMethods.GetCursorPos(out var cursor);
        var area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;

        // Place it first so the window picks up that monitor's DPI, then size it for that DPI.
        AppWindow.Move(new PointInt32(area.X + (area.Width / 4), area.Y + (area.Height / 4)));
        var scale = NativeMethods.GetDpiForWindow(Hwnd) / 96.0;
        var width = (int)(WindowWidth * scale);
        var height = (int)(WindowHeight * scale);
        AppWindow.MoveAndResize(new RectInt32(
            area.X + ((area.Width - width) / 2),
            area.Y + Math.Max(0, (area.Height - height) / 3),
            width,
            height));
    }

    // ---------------------------------------------------------------- navigation

    private void PushPage(IPage page)
    {
        if (_stack.Count > 0 && ItemsList.SelectedItem is ListRow { Item: { } selected })
        {
            Frame.SelectedItem = selected; // restore this row when coming back
        }

        var frame = new PageFrame(page);
        frame.PropChanged = (_, args) =>
        {
            var name = Safe.Str(() => args?.PropertyName);
            DispatcherQueue.TryEnqueue(() => OnPagePropChanged(frame, name));
        };
        frame.ItemsChanged = (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_stack.Count > 0 && ReferenceEquals(Frame, frame))
            {
                Refresh();
            }
        });

        try
        {
            page.PropChanged += frame.PropChanged;
            if (page is INotifyItemsChanged notify)
            {
                notify.ItemsChanged += frame.ItemsChanged;
            }
        }
        catch (Exception)
        {
        }

        _stack.Add(frame);
        LoadCurrent();
    }

    private void PopPage()
    {
        if (_stack.Count <= 1)
        {
            return;
        }

        Detach(_stack[^1]);
        _stack.RemoveAt(_stack.Count - 1);
        LoadCurrent();
    }

    private void GoHome(bool clearSearch)
    {
        while (_stack.Count > 1)
        {
            Detach(_stack[^1]);
            _stack.RemoveAt(_stack.Count - 1);
        }

        if (clearSearch && _stack.Count == 1 && Frame.Search.Length > 0)
        {
            Frame.Search = string.Empty;
            if (Frame.Page is IDynamicListPage dynamic)
            {
                RunWork(() => dynamic.SearchText = string.Empty);
            }
        }

        LoadCurrent();
    }

    private static void Detach(PageFrame frame)
    {
        try
        {
            frame.Page.PropChanged -= frame.PropChanged;
            if (frame.Page is INotifyItemsChanged notify)
            {
                notify.ItemsChanged -= frame.ItemsChanged;
            }
        }
        catch (Exception)
        {
        }
    }

    private void LoadCurrent()
    {
        MoreFlyout.Hide();
        var frame = Frame;
        var page = frame.Page;

        // CmdPal: the root page shows the app icon; inner pages show back + page icon.
        BackSpacer.Visibility = IsHome ? Visibility.Visible : Visibility.Collapsed;
        RootIcon.Visibility = IsHome ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = IsHome ? Visibility.Collapsed : Visibility.Visible;
        PageIcon.Visibility = IsHome ? Visibility.Collapsed : Visibility.Visible;
        PageIcon.Icon = Safe.Obj(() => page.Icon) ?? Safe.Obj(() => _topLevel.Icon);

        var title = PageTitleOf(page);
        PageTitle.Text = IsHome ? string.Empty : title;
        SettingsButton.Visibility = IsHome && _settingsCommand is not null ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Visibility = IsHome ? Visibility.Collapsed : Visibility.Visible;
        UpdateLoading();

        _suppressSearchEvent = true;
        SearchBox.Text = frame.Search;
        SearchBox.SelectionStart = SearchBox.Text.Length;
        _suppressSearchEvent = false;

        if (page is IListPage list)
        {
            SetSearchVisible(true);
            SearchBox.PlaceholderText = Placeholder(list);
            ItemsList.Visibility = Visibility.Visible;
            ContentScroller.Visibility = Visibility.Collapsed;
            ContentHost.Children.Clear();
            SetupFilters(list);
            _selectFirstOnRefresh = !frame.HasLoaded;
            Refresh();
        }
        else if (page is IContentPage)
        {
            // CmdPal hides the search box on content pages (SearchBarCollapsed state).
            SetSearchVisible(false);
            FilterBox.Visibility = Visibility.Collapsed;
            ItemsList.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Collapsed;
            ContentScroller.Visibility = Visibility.Visible;
            Refresh();
        }

        FocusSearch(selectAll: false);
    }

    private void SetSearchVisible(bool visible)
    {
        SearchBox.IsEnabled = visible;
        SearchBox.Opacity = visible ? 1 : 0;
        TopBarGrid.BorderThickness = new Thickness(0, 0, 0, visible ? 1 : 0);
    }

    private static string PageTitleOf(IPage page)
    {
        var title = Safe.Str(() => page.Title);
        return title.Length > 0 ? title : Safe.Str(() => page.Name);
    }

    private static string Placeholder(IListPage list)
        => Safe.Str(() => list.PlaceholderText) is { Length: > 0 } placeholder ? placeholder : "Type here to search...";

    private void OnPagePropChanged(PageFrame frame, string property)
    {
        if (_stack.Count == 0 || !ReferenceEquals(Frame, frame))
        {
            return;
        }

        switch (property)
        {
            case nameof(IPage.IsLoading):
                UpdateLoading();
                break;
            case nameof(IListPage.PlaceholderText):
            case nameof(IPage.Title):
            case nameof(IPage.Name):
            case nameof(IListPage.Filters):
                if (frame.Page is IListPage list)
                {
                    SearchBox.PlaceholderText = Placeholder(list);
                    if (property == nameof(IListPage.Filters))
                    {
                        SetupFilters(list);
                    }
                }

                if (!IsHome)
                {
                    PageTitle.Text = PageTitleOf(frame.Page);
                }

                break;
            case nameof(IListPage.ShowDetails):
            case nameof(IListPage.EmptyContent):
            case nameof(IContentPage.Details):
            case nameof(IContentPage.Commands):
                Refresh();
                break;
        }
    }

    private void UpdateLoading()
    {
        var loading = false;
        try
        {
            loading = Frame.Page.IsLoading;
        }
        catch (Exception)
        {
        }

        LoadingBar.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- list pages

    private void Refresh()
    {
        var frame = Frame;
        var version = Interlocked.Increment(ref _fetchVersion);

        if (frame.Page is IListPage list)
        {
            var search = frame.Search;
            var localFilter = list is not IDynamicListPage;
            RunWork(() =>
            {
                var items = list.GetItems() ?? [];
                IEnumerable<IListItem> visible = items.Where(i => i is not null);
                if (localFilter && search.Length > 0)
                {
                    visible = visible.Where(i =>
                        Safe.Str(() => i.Title).Contains(search, StringComparison.OrdinalIgnoreCase)
                        || Safe.Str(() => i.Subtitle).Contains(search, StringComparison.OrdinalIgnoreCase));
                }

                var entries = visible.Select(ListRow.FromItem).ToList();
                var showDetails = false;
                ICommandItem? empty = null;
                try
                {
                    showDetails = list.ShowDetails;
                    empty = list.EmptyContent;
                }
                catch (Exception)
                {
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    if (version == _fetchVersion && ReferenceEquals(Frame, frame))
                    {
                        frame.HasLoaded = true;
                        frame.ShowDetails = showDetails;
                        ApplyEntries(frame, entries, empty);
                    }
                });
            });
        }
        else if (frame.Page is IContentPage content)
        {
            RunWork(() =>
            {
                var contents = content.GetContent() ?? [];
                IDetails? details = null;
                try
                {
                    details = content.Details;
                }
                catch (Exception)
                {
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    if (version == _fetchVersion && ReferenceEquals(Frame, frame))
                    {
                        RenderContent(frame, contents);
                        RenderDetails(details);
                        UpdateCommandBar();
                    }
                });
            });
        }
    }

    private void ApplyEntries(PageFrame frame, List<ListRow> entries, ICommandItem? emptyContent)
    {
        var previous = ItemsList.SelectedItem as ListRow;
        var previousIndex = previous is null ? -1 : _rows.IndexOf(previous);
        if (frame.SelectedItem is { } remembered)
        {
            previous = entries.FirstOrDefault(e => ReferenceEquals(e.Item, remembered)) ?? previous;
            frame.SelectedItem = null;
        }

        // Insert CmdPal-style section headers where the Section changes.
        var rows = new List<ListRow>(entries.Count + 4);
        var section = string.Empty;
        foreach (var entry in entries)
        {
            if (entry.Section.Length > 0 && !string.Equals(entry.Section, section, StringComparison.Ordinal))
            {
                rows.Add(ListRow.Header(entry.Section));
            }

            section = entry.Section;
            rows.Add(entry);
        }

        _rows = rows;
        ItemsList.ItemsSource = rows;

        if (entries.Count > 0)
        {
            ListRow? select = null;
            if (!_selectFirstOnRefresh && previous is not null)
            {
                select = entries.FirstOrDefault(e => ReferenceEquals(e.Item, previous.Item))
                    ?? entries.FirstOrDefault(e => e.Title == previous.Title && e.Subtitle == previous.Subtitle);
            }

            if (select is null && !_selectFirstOnRefresh && previousIndex > 0)
            {
                select = rows.Skip(Math.Min(previousIndex, rows.Count - 1)).FirstOrDefault(r => !r.IsSection);
            }

            select ??= entries[0];
            ItemsList.SelectedItem = select;
            ItemsList.ScrollIntoView(select);
        }

        _selectFirstOnRefresh = false;
        _emptyContent = emptyContent;
        var showEmpty = entries.Count == 0 && emptyContent is not null;
        EmptyPanel.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        ItemsList.Visibility = showEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (showEmpty)
        {
            EmptyIcon.Icon = Safe.Obj(() => emptyContent!.Icon) ?? Safe.Obj(() => emptyContent!.Command?.Icon);
            EmptyTitle.Text = Safe.Str(() => emptyContent!.Title);
            EmptySubtitle.Text = Safe.Str(() => emptyContent!.Subtitle);
        }

        UpdateSelectionDependent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ItemsList.SelectedItem is ListRow { IsSection: true })
        {
            return;
        }

        UpdateSelectionDependent();
    }

    private void UpdateSelectionDependent()
    {
        if (Frame.Page is not IListPage)
        {
            return;
        }

        IDetails? details = null;
        if (ItemsList.SelectedItem is ListRow { Item: { } item } && Frame.ShowDetails)
        {
            details = Safe.Obj(() => item.Details);
        }

        RenderDetails(details);
        UpdateCommandBar();
    }

    private void SetupFilters(IListPage list)
    {
        IFilters? filters = null;
        IFilterItem[] items = [];
        try
        {
            filters = list.Filters;
            items = filters?.GetFilters() ?? [];
        }
        catch (Exception)
        {
        }

        FilterBox.SelectionChanged -= OnFilterChanged;
        FilterBox.Items.Clear();
        var current = Safe.Str(() => filters?.CurrentFilterId);
        foreach (var item in items.OfType<IFilter>())
        {
            var combo = new ComboBoxItem { Content = Safe.Str(() => item.Name), Tag = Safe.Str(() => item.Id) };
            FilterBox.Items.Add(combo);
            if ((string)combo.Tag == current)
            {
                FilterBox.SelectedItem = combo;
            }
        }

        FilterBox.Tag = filters;
        FilterBox.Visibility = FilterBox.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBox.SelectionChanged += OnFilterChanged;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterBox.Tag is IFilters filters && FilterBox.SelectedItem is ComboBoxItem { Tag: string id })
        {
            _selectFirstOnRefresh = true;
            RunWork(() => filters.CurrentFilterId = id);
            Refresh();
            FocusSearch(selectAll: false);
        }
    }

    // ---------------------------------------------------------------- search

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchEvent || _stack.Count == 0 || Frame.Page is not IListPage list)
        {
            return;
        }

        var text = SearchBox.Text;
        Frame.Search = text;
        _selectFirstOnRefresh = true;
        if (list is IDynamicListPage dynamic)
        {
            RunWork(() => dynamic.SearchText = text);
        }

        Refresh();
    }

    private void FocusSearch(bool selectAll)
    {
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_stack.Count == 0)
            {
                return;
            }

            if (Frame.Page is IContentPage)
            {
                if (Frame.FirstInput is { } input)
                {
                    input.Focus(FocusState.Programmatic);
                }
                else
                {
                    ContentScroller.Focus(FocusState.Programmatic);
                }

                return;
            }

            SearchBox.Focus(FocusState.Programmatic);
            if (selectAll)
            {
                SearchBox.SelectAll();
            }
        });
    }

    // ---------------------------------------------------------------- content pages

    private void RenderContent(PageFrame frame, IContent[] contents)
    {
        foreach (var (content, handler) in frame.ContentHandlers)
        {
            try
            {
                content.PropChanged -= handler;
            }
            catch (Exception)
            {
            }
        }

        frame.ContentHandlers.Clear();
        frame.FirstInput = null;
        ContentHost.Children.Clear();

        foreach (var content in contents.Where(c => c is not null))
        {
            // ContentPage.xaml: each content block sits in Margin 0,4,4,4 / Padding 12,8,8,8.
            var holder = new ContentControl
            {
                Margin = new Thickness(0, 4, 4, 4),
                Padding = new Thickness(12, 8, 8, 8),
                IsTabStop = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            ContentHost.Children.Add(holder);
            RenderContentInto(frame, holder, content);

            Windows.Foundation.TypedEventHandler<object, IPropChangedEventArgs> handler = (_, _) =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ReferenceEquals(Frame, frame))
                    {
                        RenderContentInto(frame, holder, content);
                    }
                });
            try
            {
                content.PropChanged += handler;
                frame.ContentHandlers.Add((content, handler));
            }
            catch (Exception)
            {
            }
        }

        FocusSearch(selectAll: false);
    }

    private void RenderContentInto(PageFrame frame, ContentControl holder, IContent content)
    {
        switch (content)
        {
            case IFormContent form:
                var template = Safe.Str(() => form.TemplateJson);
                var data = Safe.Str(() => form.DataJson);
                holder.Content = AdaptiveCardRenderer.Render(template, data, (inputs, actionData) => SubmitForm(form, inputs, actionData), out var first);
                frame.FirstInput ??= first;
                break;
            case IMarkdownContent markdown:
                holder.Content = Markdown.Create(Safe.Str(() => markdown.Body));
                break;
            case IPlainTextContent plain:
                var mono = false;
                var wrap = true;
                try
                {
                    mono = plain.FontFamily == Microsoft.CommandPalette.Extensions.FontFamily.Monospace;
                    wrap = plain.WrapWords;
                }
                catch (Exception)
                {
                }

                var text = new TextBlock
                {
                    Text = Safe.Str(() => plain.Text),
                    IsTextSelectionEnabled = true,
                    TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                };
                if (mono)
                {
                    text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                }

                holder.Content = text;
                break;
            case IImageContent image:
                holder.Content = IconLoader.Create(Safe.Obj(() => image.Image), 480, 900);
                break;
            case ITreeContent tree:
                var panel = new StackPanel { Spacing = 8 };
                if (Safe.Obj(() => tree.RootContent) is { } root)
                {
                    var rootHolder = new ContentControl { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    panel.Children.Add(rootHolder);
                    RenderContentInto(frame, rootHolder, root);
                }

                foreach (var child in Safe.Obj(() => tree.GetChildren()) ?? [])
                {
                    var childHolder = new ContentControl { IsTabStop = false, Margin = new Thickness(8), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    panel.Children.Add(childHolder);
                    RenderContentInto(frame, childHolder, child);
                }

                holder.Content = panel;
                break;
        }
    }

    private void SubmitForm(IFormContent form, string inputs, string data)
    {
        RunCommand(() => form.SubmitForm(inputs, data));
    }

    // ---------------------------------------------------------------- details card (Controls/DetailsPane.xaml)

    private void RenderDetails(IDetails? details)
    {
        DetailsHost.Children.Clear();
        if (details is null)
        {
            DetailsContent.Visibility = Visibility.Collapsed;
            ContentGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            DetailsColumn.Width = new GridLength(0);
            return;
        }

        // ShellPage.xaml: list 3* (ContentSize default), details 2*.
        DetailsContent.Visibility = Visibility.Visible;
        ContentGrid.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
        DetailsColumn.Width = new GridLength(2, GridUnitType.Star);

        if (IconLoader.Create(Safe.Obj(() => details.HeroImage), 64, 256) is { } hero)
        {
            if (hero is Image heroImage)
            {
                heroImage.Height = double.NaN; // keep the picture's own aspect, like IconBox
                heroImage.HorizontalAlignment = HorizontalAlignment.Left;
            }

            DetailsHost.Children.Add(new Border
            {
                Width = 64,
                Margin = new Thickness(0, 0, 16, 16),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = hero,
            });
        }

        var title = Safe.Str(() => details.Title);
        if (title.Length > 0)
        {
            DetailsHost.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.WrapWholeWords,
                IsTextSelectionEnabled = true,
            });
        }

        var body = Markdown.Create(Safe.Str(() => details.Body));
        body.Margin = new Thickness(0, 4, 0, 24);
        DetailsHost.Children.Add(body);

        var metadata = new StackPanel { Spacing = 12 };
        DetailsHost.Children.Add(metadata);
        foreach (var element in Safe.Obj(() => details.Metadata) ?? [])
        {
            if (element is null)
            {
                continue;
            }

            var key = Safe.Str(() => element.Key);
            var data = Safe.Obj(() => element.Data);
            switch (data)
            {
                case IDetailsSeparator:
                    var separator = new StackPanel { Margin = new Thickness(0, 8, 8, 0) };
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        separator.Children.Add(new TextBlock
                        {
                            Text = key,
                            Margin = new Thickness(0, 8, 0, 0),
                            Style = Resource<Style>("BodyStrongTextBlockStyle"),
                            TextWrapping = TextWrapping.WrapWholeWords,
                        });
                    }
                    else
                    {
                        separator.Children.Add(new Border { BorderBrush = Resource<Brush>("DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 0, 0, 1) });
                    }

                    metadata.Children.Add(separator);
                    break;
                case IDetailsTags tags:
                    var tagPanel = new StackPanel { Spacing = 4 };
                    tagPanel.Children.Add(KeyText(key));
                    var wrap = new WrapLayoutPanel();
                    foreach (var tag in Safe.Obj(() => tags.Tags) ?? [])
                    {
                        if (tag is not null)
                        {
                            wrap.Children.Add(TagElement(new TagView(tag)));
                        }
                    }

                    tagPanel.Children.Add(wrap);
                    metadata.Children.Add(tagPanel);
                    break;
                case IDetailsLink link:
                    var linkPanel = new StackPanel();
                    linkPanel.Children.Add(KeyText(key));
                    var text = Safe.Str(() => link.Text);
                    var uri = Safe.Obj(() => link.Link);
                    if (uri is not null)
                    {
                        var button = new HyperlinkButton
                        {
                            Padding = new Thickness(0),
                            NavigateUri = uri,
                            IsTabStop = false,
                            Content = new TextBlock { Text = text.Length > 0 ? text : uri.ToString(), TextWrapping = TextWrapping.Wrap },
                        };
                        linkPanel.Children.Add(button);
                    }
                    else
                    {
                        linkPanel.Children.Add(new TextBlock
                        {
                            Text = text,
                            Style = Resource<Style>("BodyTextBlockStyle"),
                            TextWrapping = TextWrapping.WrapWholeWords,
                            IsTextSelectionEnabled = true,
                        });
                    }

                    metadata.Children.Add(linkPanel);
                    break;
                case IDetailsCommands commands:
                    var commandPanel = new StackPanel { Spacing = 4 };
                    commandPanel.Children.Add(KeyText(key));
                    foreach (var command in Safe.Obj(() => commands.Commands) ?? [])
                    {
                        if (command is null)
                        {
                            continue;
                        }

                        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        if (IconLoader.Create(Safe.Obj(() => command.Icon), 16) is { } icon)
                        {
                            icon.Margin = new Thickness(0, 3, 8, 0);
                            row.Children.Add(icon);
                        }

                        row.Children.Add(new TextBlock { Text = Safe.Str(() => command.Name), Style = Resource<Style>("BodyTextBlockStyle") });
                        var commandButton = new Button
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Style = Resource<Style>("SubtleButtonStyle"),
                            IsTabStop = false,
                            Content = row,
                        };
                        commandButton.Click += (_, _) => InvokeCommand(command, null);
                        commandPanel.Children.Add(commandButton);
                    }

                    metadata.Children.Add(commandPanel);
                    break;
            }
        }
    }

    private static TextBlock KeyText(string key) => new()
    {
        Text = key,
        Style = Resource<Style>("CaptionTextBlockStyle"),
        Foreground = Resource<Brush>("TextFillColorSecondaryBrush"),
        TextWrapping = TextWrapping.WrapWholeWords,
        IsTextSelectionEnabled = true,
        Visibility = key.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
    };

    private static Border TagElement(TagView tag)
    {
        var border = new Border
        {
            Style = Resource<Style>("TagBorderStyle"),
            Background = tag.Background,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = tag.Text, Style = Resource<Style>("TagTextStyle"), Foreground = tag.Foreground },
        };
        if (tag.ToolTip is { } tip)
        {
            ToolTipService.SetToolTip(border, tip);
        }

        return border;
    }

    private static T? Resource<T>(string key)
        where T : class
        => Application.Current.Resources.TryGetValue(key, out var value) ? value as T : null;

    // ---------------------------------------------------------------- command bar + commands

    private void UpdateCommandBar()
    {
        var primary = PrimaryCommand();
        var name = Safe.Str(() => primary?.Name);
        if (primary is not null && name.Length == 0)
        {
            name = primary is IPage ? "Open" : "Run";
        }

        PrimaryText.Text = name;
        PrimaryButton.Visibility = primary is null ? Visibility.Collapsed : Visibility.Visible;

        var entries = BuildContextEntries().Where(c => !c.IsSeparator).ToList();
        var secondary = Frame.Page is IListPage ? SecondaryEntry() : null;
        SecondaryText.Text = secondary?.Title ?? string.Empty;
        SecondaryButton.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        MoreButton.Visibility = entries.Count > (secondary is null ? 0 : 1) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>CmdPal's secondary command (Ctrl+Enter): the selected item's first More command.</summary>
    private ContextEntry? SecondaryEntry()
    {
        if (ItemsList.SelectedItem is not ListRow { Item: { } item })
        {
            return null;
        }

        return (Safe.Obj(() => item.MoreCommands) ?? []).Select(ContextEntry.From).FirstOrDefault(e => e is { IsSeparator: false });
    }

    private ICommand? PrimaryCommand()
    {
        if (Frame.Page is IListPage)
        {
            return ItemsList.SelectedItem is ListRow { Item: { } item } ? Safe.Obj(() => item.Command) : null;
        }

        return null;
    }

    private List<ContextEntry> BuildContextEntries()
    {
        var result = new List<ContextEntry>();
        IContextItem[]? source = null;
        if (Frame.Page is IListPage)
        {
            if (ItemsList.SelectedItem is ListRow { Item: { } item })
            {
                source = Safe.Obj(() => item.MoreCommands);
            }
        }
        else if (Frame.Page is IContentPage content)
        {
            source = Safe.Obj(() => content.Commands);
        }

        foreach (var item in source ?? [])
        {
            if (ContextEntry.From(item) is { } entry)
            {
                result.Add(entry);
            }
        }

        // On the home page, also offer the extension's top-level actions (Scan Library,
        // Backlog Roulette, Settings, ...) that Command Palette shows on the root item.
        if (IsHome)
        {
            var titles = new HashSet<string>(result.Select(r => r.Title), StringComparer.OrdinalIgnoreCase);
            var extra = (Safe.Obj(() => _topLevel.MoreCommands) ?? [])
                .Select(ContextEntry.From)
                .Where(e => e is { IsSeparator: false } && !titles.Contains(e.Title))
                .Cast<ContextEntry>()
                .ToList();
            if (extra.Count > 0)
            {
                if (result.Count > 0)
                {
                    result.Add(ContextEntry.Separator());
                }

                result.AddRange(extra);
            }
        }

        // No leading, trailing or doubled separators.
        var cleaned = new List<ContextEntry>(result.Count);
        foreach (var entry in result)
        {
            if (entry.IsSeparator && (cleaned.Count == 0 || cleaned[^1].IsSeparator))
            {
                continue;
            }

            cleaned.Add(entry);
        }

        if (cleaned.Count > 0 && cleaned[^1].IsSeparator)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
        }

        return cleaned;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e) => InvokeSelected();

    private void OnSecondaryClick(object sender, RoutedEventArgs e) => InvokeContext(SecondaryEntry());

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_settingsCommand is not null && Safe.Obj(() => _settingsCommand.Command) is { } command)
        {
            InvokeCommand(command, _settingsCommand);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ListRow { IsSection: false } row)
        {
            // CmdPal runs the command on a single click.
            ItemsList.SelectedItem = row;
            InvokeSelected();
        }
    }

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ListRow { IsSection: false } row)
        {
            ItemsList.SelectedItem = row;
            OpenContextMenu();
            e.Handled = true;
        }
    }

    private void OnEmptyTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_emptyContent?.Command is { } command)
        {
            InvokeCommand(command, _emptyContent);
        }
    }

    private void InvokeSelected()
    {
        if (ItemsList.SelectedItem is ListRow { Item: { } item } && Safe.Obj(() => item.Command) is { } command)
        {
            InvokeCommand(command, item);
        }
        else if (_rows.Count == 0 && _emptyContent?.Command is { } emptyCommand)
        {
            InvokeCommand(emptyCommand, _emptyContent);
        }
    }

    private void InvokeCommand(ICommand command, object? sender)
    {
        MoreFlyout.Hide();
        if (command is IPage page)
        {
            PushPage(page);
            return;
        }

        if (command is IInvokableCommand invokable)
        {
            RunCommand(() => invokable.Invoke(sender!));
        }
    }

    private void RunCommand(Func<ICommandResult?> invoke)
    {
        Interlocked.Increment(ref _runningCommands);

        // Commands run on their own thread so a long one (Scan Library, backups) never blocks typing.
        _ = Task.Run(() =>
        {
            ICommandResult? result = null;
            try
            {
                result = invoke();
            }
            catch (Exception ex)
            {
                DispatcherQueue.TryEnqueue(() => ShowToast("Command failed: " + ex.Message, MessageState.Error));
            }
            finally
            {
                Interlocked.Decrement(ref _runningCommands);
            }

            DispatcherQueue.TryEnqueue(() => HandleResult(result));
        });
    }

    private async void HandleResult(ICommandResult? result)
    {
        if (result is null)
        {
            return;
        }

        CommandResultKind kind;
        ICommandResultArgs? args;
        try
        {
            kind = result.Kind;
            args = result.Args;
        }
        catch (Exception)
        {
            return;
        }

        switch (kind)
        {
            case CommandResultKind.Dismiss:
                GoHome(clearSearch: true);
                HideLauncher();
                break;
            case CommandResultKind.GoHome:
                GoHome(clearSearch: false);
                break;
            case CommandResultKind.GoBack:
                PopPage();
                break;
            case CommandResultKind.Hide:
                HideLauncher();
                break;
            case CommandResultKind.GoToPage when args is IGoToPageArgs goTo:
                var target = Safe.Obj(() => _provider.GetCommand(goTo.PageId));
                if (goTo.NavigationMode == NavigationMode.GoHome)
                {
                    GoHome(clearSearch: false);
                }
                else if (goTo.NavigationMode == NavigationMode.GoBack)
                {
                    PopPage();
                }

                if (target is IPage targetPage)
                {
                    PushPage(targetPage);
                }

                break;
            case CommandResultKind.ShowToast when args is IToastArgs toast:
                ShowToast(Safe.Str(() => toast.Message), MessageState.Info);
                HandleResult(Safe.Obj(() => toast.Result));
                break;
            case CommandResultKind.Confirm when args is IConfirmationArgs confirm:
                await ConfirmAsync(confirm);
                break;
            default:
                // KeepOpen: pages raise their own change events, but refresh the command bar in case.
                UpdateCommandBar();
                break;
        }
    }

    private async Task ConfirmAsync(IConfirmationArgs confirm)
    {
        var critical = false;
        try
        {
            critical = confirm.IsPrimaryCommandCritical;
        }
        catch (Exception)
        {
        }

        var primary = Safe.Obj(() => confirm.PrimaryCommand);
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = Safe.Str(() => confirm.Title) is { Length: > 0 } t ? t : "Exoplanetes",
            Content = new TextBlock { Text = Safe.Str(() => confirm.Description), TextWrapping = TextWrapping.WrapWholeWords },
            PrimaryButtonText = Safe.Str(() => primary?.Name) is { Length: > 0 } n ? n : "Confirm",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = RootGrid.ActualTheme,
        };
        if (critical && Resource<Style>("CriticalButtonStyle") is { } criticalStyle)
        {
            dialog.PrimaryButtonStyle = criticalStyle;
        }

        _dialogOpen = true;
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }

        if (answer == ContentDialogResult.Primary && primary is not null)
        {
            InvokeCommand(primary, null);
        }
        else
        {
            FocusSearch(selectAll: false);
        }
    }

    // ---------------------------------------------------------------- More menu (Controls/ContextMenu.xaml)

    private void OnMoreClick(object sender, RoutedEventArgs e) => OpenContextMenu();

    private void OpenContextMenu()
    {
        _contextAll = BuildContextEntries();
        if (!_contextAll.Any(c => !c.IsSeparator))
        {
            return;
        }

        ContextFilterBox.Text = string.Empty;
        ContextList.ItemsSource = _contextAll;
        ContextList.SelectedItem = _contextAll.FirstOrDefault(c => !c.IsSeparator);
        if (MoreButton.Visibility == Visibility.Visible)
        {
            FlyoutBase.ShowAttachedFlyout(MoreButton);
        }
        else
        {
            MoreFlyout.ShowAt(PrimaryButton.Visibility == Visibility.Visible ? PrimaryButton : RootGrid, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedRight });
        }
    }

    private void OnMoreOpened(object? sender, object e) => ContextFilterBox.Focus(FocusState.Programmatic);

    private void OnMoreClosed(object? sender, object e)
    {
        if (AppWindow.IsVisible)
        {
            FocusSearch(selectAll: false);
        }
    }

    private void OnContextFilterChanged(object sender, TextChangedEventArgs e)
    {
        var text = ContextFilterBox.Text.Trim();
        var filtered = text.Length == 0
            ? _contextAll
            : _contextAll.Where(c => !c.IsSeparator && c.Title.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        ContextList.ItemsSource = filtered;
        ContextList.SelectedItem = filtered.FirstOrDefault(c => !c.IsSeparator);
    }

    private void OnContextFilterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down:
                MoveContextSelection(1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                MoveContextSelection(-1);
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                InvokeContext(ContextList.SelectedItem as ContextEntry);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                MoreFlyout.Hide();
                e.Handled = true;
                break;
            case VirtualKey.K when IsDown(VirtualKey.Control):
                MoreFlyout.Hide();
                e.Handled = true;
                break;
        }
    }

    private void MoveContextSelection(int delta)
    {
        if (ContextList.ItemsSource is not List<ContextEntry> items || items.Count == 0)
        {
            return;
        }

        var index = ContextList.SelectedIndex;
        for (var step = 0; step < items.Count; step++)
        {
            index = (index + delta + items.Count) % items.Count;
            if (!items[index].IsSeparator)
            {
                ContextList.SelectedIndex = index;
                ContextList.ScrollIntoView(items[index]);
                return;
            }
        }
    }

    private void OnContextItemClick(object sender, ItemClickEventArgs e) => InvokeContext(e.ClickedItem as ContextEntry);

    private void InvokeContext(ContextEntry? entry)
    {
        if (entry?.Item is { } item && Safe.Obj(() => item.Command) is { } command)
        {
            MoreFlyout.Hide();
            InvokeCommand(command, item);
        }
    }

    private bool TryInvokeShortcut(VirtualKey key)
    {
        if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return false;
        }

        var wanted = VirtualKeyModifiers.None;
        if (IsDown(VirtualKey.Control))
        {
            wanted |= VirtualKeyModifiers.Control;
        }

        if (IsDown(VirtualKey.Menu))
        {
            wanted |= VirtualKeyModifiers.Menu;
        }

        if (IsDown(VirtualKey.Shift))
        {
            wanted |= VirtualKeyModifiers.Shift;
        }

        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
        {
            wanted |= VirtualKeyModifiers.Windows;
        }

        if (wanted == VirtualKeyModifiers.None)
        {
            return false;
        }

        foreach (var entry in BuildContextEntries())
        {
            if (entry.Item is not { } item)
            {
                continue;
            }

            KeyChord chord;
            try
            {
                chord = item.RequestedShortcut;
            }
            catch (Exception)
            {
                continue;
            }

            if (chord.Vkey == (int)key && chord.Modifiers == wanted && Safe.Obj(() => item.Command) is { } command)
            {
                InvokeCommand(command, item);
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- keyboard

    private static bool IsDown(VirtualKey key)
        => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var key = e.Key;
        var ctrl = IsDown(VirtualKey.Control);
        var alt = IsDown(VirtualKey.Menu);
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject;
        var inSearch = ReferenceEquals(focused, SearchBox);
        var isList = Frame.Page is IListPage;

        if (key == VirtualKey.Escape)
        {
            if (!IsHome)
            {
                PopPage();
            }
            else if (SearchBox.Text.Length > 0)
            {
                SearchBox.Text = string.Empty;
            }
            else
            {
                HideLauncher();
            }

            e.Handled = true;
            return;
        }

        if (ctrl && key == VirtualKey.K)
        {
            OpenContextMenu();
            e.Handled = true;
            return;
        }

        if (alt && key == VirtualKey.Left && !IsHome)
        {
            PopPage();
            e.Handled = true;
            return;
        }

        if (key == VirtualKey.Back && inSearch && SearchBox.Text.Length == 0 && !IsHome)
        {
            PopPage();
            e.Handled = true;
            return;
        }

        if (TryInvokeShortcut(key))
        {
            e.Handled = true;
            return;
        }

        if (!isList || !(inSearch || ReferenceEquals(focused, ItemsList)))
        {
            return;
        }

        switch (key)
        {
            case VirtualKey.Enter when ctrl:
                InvokeContext(SecondaryEntry());
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                InvokeSelected();
                e.Handled = true;
                break;
            case VirtualKey.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                MoveSelection(8);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                MoveSelection(-8);
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        var items = _rows.Where(r => !r.IsSection).ToList();
        if (items.Count == 0)
        {
            return;
        }

        var index = ItemsList.SelectedItem is ListRow current ? items.IndexOf(current) : -1;
        var next = Math.Abs(delta) == 1
            ? (index + delta + items.Count) % items.Count // wrap like Command Palette
            : Math.Clamp(index + delta, 0, items.Count - 1);

        ItemsList.SelectedItem = items[next];
        ItemsList.ScrollIntoView(items[next]);
        LoadMoreIfNeeded(next, items.Count);
    }

    private void LoadMoreIfNeeded(int index, int count)
    {
        if (index < count - 5 || Frame.Page is not IListPage list)
        {
            return;
        }

        var hasMore = false;
        try
        {
            hasMore = list.HasMoreItems;
        }
        catch (Exception)
        {
        }

        if (hasMore)
        {
            RunWork(list.LoadMore);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => PopPage();

    // ---------------------------------------------------------------- status messages (InfoBar)

    private void ShowStatus(IStatusMessage message)
    {
        _currentStatus = message;
        var state = MessageState.Info;
        IProgressState? progress = null;
        try
        {
            state = message.State;
            progress = message.Progress;
        }
        catch (Exception)
        {
        }

        ShowToast(Safe.Str(() => message.Message), state, progress);
        _toastTimer.Stop(); // the toolkit hides it via HideStatus
    }

    private void HideStatus(IStatusMessage message)
    {
        if (ReferenceEquals(message, _currentStatus))
        {
            _currentStatus = null;
            ClearToast();
        }
    }

    private void ShowToast(string text, MessageState state, IProgressState? progress = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        StatusBar.Message = text;
        StatusBar.Severity = state switch
        {
            MessageState.Success => InfoBarSeverity.Success,
            MessageState.Warning => InfoBarSeverity.Warning,
            MessageState.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational,
        };

        if (progress is not null)
        {
            StatusProgress.Visibility = Visibility.Visible;
            try
            {
                StatusProgress.IsIndeterminate = progress.IsIndeterminate;
                StatusProgress.Value = progress.ProgressPercent;
            }
            catch (Exception)
            {
            }
        }
        else
        {
            StatusProgress.Visibility = Visibility.Collapsed;
        }

        StatusBar.IsOpen = true;
        StatusHost.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ClearToast()
    {
        _toastTimer.Stop();
        StatusBar.IsOpen = false;
        StatusHost.Visibility = Visibility.Collapsed;
    }

    private void OnStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        StatusHost.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Runs page / command work off the UI thread, in order, like Command Palette does.</summary>
    private void RunWork(Action action)
    {
        lock (_workLock)
        {
            _work = _work.ContinueWith(
                _ =>
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("[Exoplanetes] " + ex);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private sealed class PageFrame(IPage page)
    {
        public IPage Page { get; } = page;

        public string Search { get; set; } = string.Empty;

        public bool HasLoaded { get; set; }

        public bool ShowDetails { get; set; }

        public IListItem? SelectedItem { get; set; }

        public Control? FirstInput { get; set; }

        public Windows.Foundation.TypedEventHandler<object, IPropChangedEventArgs>? PropChanged { get; set; }

        public Windows.Foundation.TypedEventHandler<object, IItemsChangedEventArgs>? ItemsChanged { get; set; }

        public List<(IContent Content, Windows.Foundation.TypedEventHandler<object, IPropChangedEventArgs> Handler)> ContentHandlers { get; } = [];
    }
}

/// <summary>
/// Command Palette's default backdrop: desktop acrylic with tint 0.5 / luminosity 0.9
/// (Microsoft.CmdPal.UI.ViewModels/BackdropStyles.cs, Acrylic).
/// </summary>
#pragma warning disable CA1001 // The controller is disposed in OnTargetDisconnected, the backdrop's own lifetime hook.
internal sealed partial class CmdPalAcrylicBackdrop : SystemBackdrop
#pragma warning restore CA1001
{
    private DesktopAcrylicController? _controller;

    protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (!DesktopAcrylicController.IsSupported())
        {
            return;
        }

        var dark = IconLoader.IsDarkTheme;
        var tint = dark ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20) : Windows.UI.Color.FromArgb(255, 0xF3, 0xF3, 0xF3);
        _controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Base,
            TintColor = tint,
            FallbackColor = tint,
            TintOpacity = 0.5f,
            LuminosityOpacity = 0.9f,
        };
        _controller.AddSystemBackdropTarget(connectedTarget);
        var configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        configuration.IsInputActive = true; // keep the acrylic while a picker or dialog has focus
        _controller.SetSystemBackdropConfiguration(configuration);
    }

    protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
        _controller?.Dispose();
        _controller = null;
    }
}
