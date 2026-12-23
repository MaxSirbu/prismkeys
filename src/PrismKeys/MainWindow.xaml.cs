using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrismKeys;

public partial class MainWindow : Window
{
    static readonly string[] PaletteColors =
        { "#FF0000", "#FF5A00", "#FFC800", "#78FF00", "#00FF00", "#00FFB4", "#00C8FF", "#0032FF", "#7800FF", "#FF00C8", "#FFFFFF" };

    readonly Store store;
    readonly Settings settings;
    readonly Player player;
    readonly KeyEffect[] effects = KeyEffect.CreateAll(); // made again in place when the keyboard changes
    readonly List<string> order; // effect ids as listed, without regard to favorites
    readonly ListDrag drag;
    readonly ObservableCollection<Animation> animations;
    Rgb[] shown = new Rgb[Keys.Count];
    readonly DispatcherTimer screenTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stack<(Rgb[][] Frames, int Selected)> undo = new();
    readonly Previews previews = new();
    readonly System.Windows.Data.ListCollectionView listed;

    enum Page { Effects, Effect, Mine, Create, Settings }
    bool started; // the effect chosen at start is not counted as used
    Page page;
    bool navigating;

    KeyEffect? effect;         // exactly one of effect / animation is set
    Animation? animation;
    Animation? dirty;       // changed since the last save
    Rgb paint;
    bool loading = true, playing;
    string? notice;
    DateTime noticeUntil;
    Tray? tray;
    Mutex? liveLock;        // held while sending, so two programs never drive the keyboard at once
    bool finished;

    /// <summary>The user is done with the app, as opposed to just closing the window to the tray.</summary>
    public event Action? Exited;

    public MainWindow(Store store)
    {
        this.store = store;
        settings = store.LoadSettings();
        Lang.Current.Romanian = settings.Language == "ro";
        InitializeComponent();
        animations = new(store.LoadAll(out var unreadable));
        if (unreadable.Count > 0) Notify(Lang.T("Could not read: ", "Fișier necitit: ") + string.Join(", ", unreadable));

        foreach (var e in effects)
        {
            if (!settings.Effects.TryGetValue(e.Id, out var saved) || saved == null) continue;
            e.Speed = Math.Clamp(saved.Speed, SpeedSlider.Minimum, SpeedSlider.Maximum);
            for (int i = 0; i < Math.Min(e.Colors.Length, saved.Colors?.Length ?? 0); i++)
                if (Rgb.TryParse(saved.Colors![i], out var c)) e.Colors[i] = c;
        }

        settings.Favorites ??= new();
        WeatherSource.Shared.Place = settings.WeatherPlace;
        order = CompleteOrder(settings.Order);
        foreach (var e in effects) e.Favorite = settings.Favorites.Contains(e.Id);
        settings.Used ??= new();
        listed = new System.Windows.Data.ListCollectionView(effects) { CustomSort = Comparer<KeyEffect>.Create(CompareListed), Filter = Shows };
        listed.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(KeyEffect.Group)));
        EffectList.ItemsSource = listed;
        drag = new(EffectList, DragLayer, EffectClicked, MoveEffect);
        AnimationList.ItemsSource = animations;
        KindAll.IsChecked = true;
        ApplyView();
        ShowSort();
        foreach (var hex in PaletteColors)
        {
            var c = Rgb.Parse(hex);
            var b = Swatch(c, hex);
            b.Click += (_, _) => SetPaint(c);
            Palette.Children.Add(b);
        }
        SetPaint(Rgb.TryParse(settings.Color, out var last) ? last : Rgb.Parse(PaletteColors[0]));

        player = new Player(effects[0]) { ShowVolume = settings.ShowVolume };
        BrightnessSlider.Value = Math.Clamp(settings.Brightness, 0, 1) * 100;
        ShowBrightness();
        loading = false;

        if (animations.FirstOrDefault(a => AnimationKey(a) == settings.Selected) is { } mine) AnimationList.SelectedItem = mine;
        else EffectList.SelectedItem = effects.FirstOrDefault(e => e.Id == settings.Selected) ?? effects[0];
        ShowPage(Page.Effects);
        started = true;
        settings.Shapes ??= new();
        settings.Keyboard ??= KeyboardSearch.Automatic;
        player.Choice = settings.Keyboard;
        player.Found += c => Dispatcher.BeginInvoke(() => KeyboardAnswered(c));
        if (settings.LastKeyboard?.Layout() is { } known) (foundLayout, lastKeyboard) = (known, settings.LastKeyboard.Key);
        FollowShape();

        Board.StrokeStarted += () => { if (animation != null) PushUndo(); };
        Board.KeyTouched += KeyTouched;
        screenTimer.Tick += (_, _) => UpdateScreen();
        statusTimer.Tick += (_, _) => UpdateStatus();
        saveTimer.Tick += (_, _) => SaveNow();
        Loaded += (_, _) => { if (EffectList.SelectedItem != null) EffectList.ScrollIntoView(EffectList.SelectedItem); };
        player.Start();
        ShowPreview(true);
        statusTimer.Start();
        UpdateStatus();
        ShowEmptyHint();
    }

    // ---- another keyboard

    KeyLayout foundLayout = KeyShapes.AulaF75; // as the keyboard described itself, before the user's own choice of shape
    LinkLed[] foundLeds = Array.Empty<LinkLed>();
    string lastKeyboard = AulaLink.KeyPrefix + "00CD";
    List<FoundKeyboard> foundKeyboards = new();
    bool searching;

    sealed record Choice(string? Key, string Text) { public override string ToString() => Text; }

    /// <summary>The keyboard the shape settings are about.</summary>
    string ShapeKey => settings.Keyboard == KeyboardSearch.Automatic ? lastKeyboard : settings.Keyboard;

    void KeyboardAnswered(Connection c)
    {
        if (finished || player.Connected != c) return;
        if (c.Found.Via == OpenRgbLink.Name && c.Found.Key != lastKeyboard)
            Notify(Lang.T("This keyboard plays through OpenRGB. Please read the note about it in Settings.", "Tastatura asta merge prin OpenRGB. Citește nota despre ea din Setări."));
        (foundLayout, foundLeds, lastKeyboard) = (c.Link.Layout, c.Link.Leds, c.Found.Key);
        settings.LastKeyboard = Settings.SavedKeyboard.Of(c.Found.Key, foundLayout);
        if (!foundKeyboards.Exists(k => k.Key == c.Found.Key)) foundKeyboards.Add(c.Found);
        FollowShape();
        QueueSave();
        UpdateStatus();
        ShowKeyboard();
    }

    void FollowShape()
    {
        var own = settings.Shapes.GetValueOrDefault(ShapeKey);
        UseLayout(LinkLayout.Choose(foundLayout, foundLeds, own?.Shape, own?.Iso));
    }

    void ShowKeyboard()
    {
        bool was = loading;
        loading = true;
        var keyboards = new List<Choice> { new(KeyboardSearch.Automatic, Lang.T("Automatic", "Automat")) };
        keyboards.AddRange(foundKeyboards.Select(k => new Choice(k.Key, k.Via == "USB" ? k.Name : $"{k.Name} ({k.Via})")));
        if (!keyboards.Exists(k => k.Key == settings.Keyboard))
            keyboards.Add(new(settings.Keyboard, (settings.LastKeyboard?.Key == settings.Keyboard ? settings.LastKeyboard.Name + " " : "") + Lang.T("(not connected)", "(neconectată)")));
        KeyboardBox.ItemsSource = keyboards;
        KeyboardBox.SelectedItem = keyboards.Find(k => k.Key == settings.Keyboard);

        var own = settings.Shapes.GetValueOrDefault(ShapeKey);
        var shapes = new List<Choice> { new(null, Lang.T("Automatic", "Automat")) };
        shapes.AddRange(KeyShapes.All.Select(s => new Choice(s.Id, s.Name)));
        ShapeBox.ItemsSource = shapes;
        ShapeBox.SelectedItem = shapes.Find(s => s.Key == own?.Shape) ?? shapes[0];
        IsoBox.IsChecked = Keys.Current.Iso;
        IsoBox.IsEnabled = KeyShapes.Find(Keys.Current.Shape) is { } shape && KeyShapes.Build(shape, iso: true).Iso;

        KeyboardSearchButton.IsEnabled = !searching;
        KeyboardNote.Text = searching ? Lang.T("Looking for keyboards…", "Caut tastaturi…")
            : player.Connected is { } c ? Lang.T($"Playing on {c.Found.Name}, {Keys.Count} keys.", $"Rulează pe {c.Found.Name}, {Keys.Count} de taste.")
            : foundKeyboards.Count == 0 ? Lang.T("Press Search to list the keyboards that are connected now.", "Apasă Caută ca să vezi tastaturile conectate acum.")
            : Lang.T($"Drawn with {Keys.Count} keys.", $"Desenată cu {Keys.Count} de taste.");
        if (!searching && (player.Connected is { } now ? now.Found.Via : foundKeyboards.Find(k => k.Key == settings.Keyboard)?.Via) == OpenRgbLink.Name) KeyboardNote.Text += "\n" + OpenRgbLink.Warning;
        loading = was;
    }

    async void SearchKeyboards(object s, RoutedEventArgs e)
    {
        if (searching) return;
        searching = true;
        ShowKeyboard();
        try { foundKeyboards = await Task.Run(KeyboardSearch.Find); }
        finally { searching = false; }
        if (finished) return;
        ShowKeyboard();
        if (UsbLink.InTheWay(KeyboardSearch.Automatic) is { } program) KeyboardNote.Text = Lang.T($"{program} is using a keyboard. Close it completely, including next to the clock, then search again.",
            $"{program} folosește o tastatură. Închide-l complet, inclusiv din zona de lângă ceas, apoi caută din nou.");
        else if (foundKeyboards.Count == 0) KeyboardNote.Text = Lang.T("Found none. Plug the keyboard in with its cable. If PrismKeys does not know it, it may still work through OpenRGB, opened first.",
            "Nu am găsit niciuna. Conectează tastatura prin cablu. Dacă PrismKeys nu o cunoaște, poate merge prin OpenRGB, deschis înainte.");
    }

    void KeyboardPicked(object s, SelectionChangedEventArgs e)
    {
        if (loading || KeyboardBox.SelectedItem is not Choice { Key: { } key } || key == settings.Keyboard) return;
        settings.Keyboard = key;
        player.Choice = key;
        FollowShape();
        QueueSave();
        UpdateStatus();
        ShowKeyboard();
    }

    void ShapePicked(object s, SelectionChangedEventArgs e)
    {
        if (loading || ShapeBox.SelectedItem is not Choice picked) return;
        ChangeShape(picked.Key, settings.Shapes.GetValueOrDefault(ShapeKey)?.Iso);
    }

    void IsoClicked(object s, RoutedEventArgs e)
    {
        if (!loading) ChangeShape(settings.Shapes.GetValueOrDefault(ShapeKey)?.Shape, IsoBox.IsChecked == true);
    }

    void ChangeShape(string? shape, bool? iso)
    {
        if (iso == foundLayout.Iso) iso = null;
        if (shape == null && iso == null) settings.Shapes.Remove(ShapeKey);
        else settings.Shapes[ShapeKey] = new(shape, iso);
        FollowShape();
        QueueSave();
        ShowKeyboard();
    }

    bool changingLayout;

    /// <summary>Everything drawn and played moves to another set of keys: effects are made for it, own animations keep their colours by key.</summary>
    internal void UseLayout(KeyLayout next)
    {
        if (next.Same(Keys.Current)) return;
        int frame = FrameIndex;
        changingLayout = true;
        previews.Leave();
        player.ChangeLayout(next, () =>
        {
            var made = KeyEffect.CreateAll();
            for (int i = 0; i < effects.Length; i++)
            {
                var old = effects[i];
                (made[i].Speed, made[i].Colors, made[i].Favorite) = (old.Speed, old.Colors, old.Favorite);
                if (earlier.IndexOf(old) is >= 0 and var at) earlier[at] = made[i];
                if (effect == old) effect = made[i];
                if (menuFor == old) menuFor = made[i];
                effects[i] = made[i];
            }
            foreach (var a in animations) a.Fit(next);
            return (ILightSource?)animation ?? effect!;
        });
        shown = new Rgb[Keys.Count];
        undo.Clear(); // its frames are of the other keyboard
        previews.LayoutChanged();
        listed.Refresh();
        EffectList.SelectedItem = animation == null ? effect : null;
        changingLayout = false;
        SortEffects();
        RefreshCards(EffectList);
        RefreshCards(AnimationList);
        if (animation != null) RebuildTimeline(frame);
        Board.InvalidateVisual();
        KeyboardPicture.InvalidateVisual();
        UpdateScreen();
    }

    static string AnimationKey(Animation a) => "file:" + Path.GetFileName(a.Path);

    Button Swatch(Rgb c, string name)
    {
        var b = new Button { Style = (Style)FindResource("Swatch"), Background = KeyboardView.Solid(c) };
        AutomationProperties.SetName(b, name);
        return b;
    }

    // ---- choosing what plays

    /// <summary>What played before, latest last, so deleting an animation goes back to it.</summary>
    readonly List<object> earlier = new();

    void Remember(object picked)
    {
        if (((object?)effect ?? animation) is not { } current || current == picked) return;
        earlier.Remove(picked);
        earlier.Remove(current);
        earlier.Add(current);
        if (earlier.Count > 30) earlier.RemoveAt(0);
    }

    void EffectPicked(object s, SelectionChangedEventArgs e)
    {
        if (changingLayout || EffectList.SelectedItem is not KeyEffect picked || picked == effect && animation == null) return; // the same one, found again after filtering
        Remember(picked);
        if (started)
        {
            var was = settings.Used.GetValueOrDefault(picked.Id);
            settings.Used[picked.Id] = new(DateTime.UtcNow, (was?.Count ?? 0) + 1);
        }
        AnimationList.SelectedItem = null;
        SaveNow();
        (effect, animation) = (picked, null);
        player.Play(picked, picked.Speed);
        ShowPanels();
    }

    void AnimationPicked(object s, SelectionChangedEventArgs e)
    {
        if (AnimationList.SelectedItem is not Animation picked || picked == animation) return;
        Remember(picked);
        EffectList.SelectedItem = null;
        SaveNow();
        (effect, animation) = (null, picked);
        undo.Clear();
        playing = false;
        picked.HeldFrame = 0;
        player.Play(picked, 1);
        ShowPanels();
        RebuildTimeline(0);
        SetPlaying(picked.FrameCount > 1);
    }

    void ShowPanels()
    {
        bool own = animation != null;
        loading = true;
        EffectHeader.Visibility = EffectPanel.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        NameRow.Visibility = EditorPanel.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        Board.Paintable = own;
        if (own)
        {
            NameBox.Text = animation!.Name;
            About.Text = Lang.T("Click or drag over keys to color them, right-click to turn them off. Saved automatically.",
                "Clic sau trage peste taste ca să le colorezi, clic dreapta ca să le stingi. Se salvează automat.");
            FrameMsSlider.Value = animation.FrameMs;
            SmoothBox.IsChecked = animation.Smooth;
            ShowFrameMs();
        }
        else
        {
            EffectTitle.Text = effect!.Name;
            TitleStar.IsChecked = effect.Favorite;
            About.Text = effect.About;
            SpeedSlider.Value = effect.Speed;
            ShowSpeed();
            ShowColorSlots();
            WeatherRow.Visibility = effect is Weather ? Visibility.Visible : Visibility.Collapsed;
            if (effect is Weather)
            {
                CityBox.Text = settings.WeatherPlace?.Name ?? "";
                PlaceChoices.Children.Clear();
                searchNote = null;
                ShowWeather();
            }
        }
        loading = false;
        settings.Selected = own ? AnimationKey(animation!) : effect!.Id;
        QueueSave();
        ShowPage(page); // the editor or the effect, whichever now plays
    }

    // ---- the four places

    void ShowPage(Page p)
    {
        if (p == Page.Effect && (effect == null || animation != null)) p = Page.Effects;
        bool changed = p != page;
        page = p;
        previews.Leave();
        bool editing = p == Page.Create && animation != null;
        EffectsPage.Visibility = Shown(p == Page.Effects);
        MinePage.Visibility = Shown(p == Page.Mine);
        SettingsPage.Visibility = Shown(p == Page.Settings);
        CreateStart.Visibility = Shown(p == Page.Create && !editing);
        StagePage.Visibility = Shown(p == Page.Effect || editing);
        navigating = true;
        (p switch { Page.Effects or Page.Effect => NavEffects, Page.Mine => NavMine, Page.Create => NavCreate, _ => NavSettings }).IsChecked = true;
        navigating = false;
        if (!changed) return;
        if (p == Page.Settings) ShowSettings();
        if (p == Page.Effects)
        {
            if (settings.EffectSort is "recent" or "most") SortEffects(); // what was just played moves up now, not under the mouse
            RefreshCards(EffectList); // colours may have changed meanwhile
            if (EffectList.SelectedItem != null) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => EffectList.ScrollIntoView(EffectList.SelectedItem));
        }
        if (p == Page.Mine) RefreshCards(AnimationList);
        if (StagePage.Visibility == Visibility.Visible) UpdateScreen();
    }

    static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    void NavPicked(object s, RoutedEventArgs e)
    {
        if (navigating) return;
        ShowPage(s == NavMine ? Page.Mine : s == NavCreate ? Page.Create : s == NavSettings ? Page.Settings : Page.Effects);
    }

    void BackClicked(object s, RoutedEventArgs e) => ShowPage(Page.Effects);

    // ---- cards or list, search and filters

    void ViewPicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.EffectView = s == EffectListButton || s == MineListButton ? "list" : "cards";
        ApplyView();
        QueueSave();
    }

    void ApplyView()
    {
        bool cards = settings.EffectView != "list", was = loading;
        loading = true;
        (cards ? EffectTilesButton : EffectListButton).IsChecked = true;
        (cards ? MineTilesButton : MineListButton).IsChecked = true;
        loading = was;
        previews.Leave();
        foreach (var (list, tile, row) in new[] { (EffectList, "EffectTile", "EffectRow"), (AnimationList, "MineTile", "MineRow") })
        {
            list.ItemTemplate = (DataTemplate)FindResource(cards ? tile : row);
            list.ItemsPanel = (ItemsPanelTemplate)FindResource(cards ? "TwoPerRow" : "OnePerRow");
            list.ItemContainerStyle = cards ? (Style)FindResource("TileWithPreview") : null; // null: the usual row
        }
        ShowSort(); // cards sit side by side, so only the list in the user's own order can be dragged
    }

    bool Shows(object o)
    {
        if (o is not KeyEffect e) return false;
        string wanted = SearchBox.Text.Trim();
        var names = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        return (wanted.Length == 0 || names.IndexOf(e.Name, wanted, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0)
            && (FavoritesOnly.IsChecked != true || e.Favorite)
            && (KindSelf.IsChecked != true || e is not IKeyReactive)
            && (KindKeys.IsChecked != true || e is IKeyReactive);
    }

    void SearchChanged(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Shown(SearchBox.Text.Length == 0);
        FilterChanged(s, e);
    }

    void FilterChanged(object s, RoutedEventArgs e)
    {
        if (listed == null) return; // still being built
        SortEffects();
    }

    void PreviewLoaded(object s, RoutedEventArgs e)
    {
        if (s is KeyboardView view && view.DataContext is { } item) view.Show(previews.Still(item));
    }

    void FramesLoaded(object s, RoutedEventArgs e)
    {
        if (s is TextBlock text && text.DataContext is Animation a) text.Text = FramesText(a);
    }

    static string FramesText(Animation a) => a.FrameCount == 1 ? Lang.T("1 frame", "1 cadru") : Lang.T($"{a.FrameCount} frames", $"{a.FrameCount} cadre");

    /// <summary>Draws the stills and counts again, for what changed while another page was shown.</summary>
    void RefreshCards(ListBox list)
    {
        foreach (var view in Inside<KeyboardView>(list)) if (view.DataContext is { } item) view.Show(previews.Still(item));
        foreach (var text in Inside<TextBlock>(list)) if (text.DataContext is Animation a && text.Style == FindResource("Small")) text.Text = FramesText(a);
    }

    static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var inner in Inside<T>(child)) yield return inner;
        }
    }

    void TileEntered(object s, MouseEventArgs e)
    {
        if (s is ListBoxItem tile && Inside<KeyboardView>(tile).FirstOrDefault() is { } view) previews.Hover(view, tile.Content);
    }

    void TileLeft(object s, MouseEventArgs e) => previews.Leave((s as ListBoxItem)?.Content);

    void EditClicked(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is not Animation a) return;
        AnimationList.SelectedItem = a;
        ShowPage(Page.Create);
    }

    void DeleteClicked(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is Animation a && ConfirmDelete(a)) Delete(a);
    }

    // ---- favorites

    (EffectGroup, int) ListPlace(KeyEffect e) => (e.Group, order.IndexOf(e.Id));

    /// <summary>The two kinds, each in the order the user picked. Favorites keep their place; the Favorites filter shows them alone.</summary>
    int CompareListed(KeyEffect a, KeyEffect b)
    {
        if (a.Group != b.Group) return a.Group.CompareTo(b.Group);
        DateTime Last(KeyEffect e) => settings.Used.GetValueOrDefault(e.Id)?.Last ?? DateTime.MinValue;
        int Count(KeyEffect e) => settings.Used.GetValueOrDefault(e.Id)?.Count ?? 0;
        int by = settings.EffectSort switch
        {
            "name" => string.Compare(a.Name, b.Name, Lang.Current.Romanian ? Romanian : System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.IgnoreCase),
            "recent" => Last(b).CompareTo(Last(a)),
            "most" => Count(b) != Count(a) ? Count(b).CompareTo(Count(a)) : Last(b).CompareTo(Last(a)),
            _ => 0,
        };
        return by != 0 ? by : ListPlace(a).CompareTo(ListPlace(b));
    }

    static readonly System.Globalization.CultureInfo Romanian = new("ro-RO"); // Ă after A, Ș after S

    DateTime sortClosed;

    void SortButtonClicked(object s, RoutedEventArgs e)
    {
        if (DateTime.Now - sortClosed < TimeSpan.FromMilliseconds(250)) { SortButton.IsChecked = false; return; } // this click just closed it
        SortMenu.IsOpen = SortButton.IsChecked == true;
    }

    void SortMenuClosed(object? s, EventArgs e)
    {
        sortClosed = DateTime.Now;
        SortButton.IsChecked = false;
    }

    void SortPicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.EffectSort = s == SortName ? "name" : s == SortRecent ? "recent" : s == SortMost ? "most" : "mine";
        SortMenu.IsOpen = false;
        ShowSort();
        SortEffects();
        QueueSave();
    }

    void ShowSort()
    {
        bool was = loading;
        loading = true;
        var (button, text) = settings.EffectSort switch
        {
            "name" => (SortName, Lang.T("By name", "Alfabetic")),
            "recent" => (SortRecent, Lang.T("Recently used", "Folosite recent")),
            "most" => (SortMost, Lang.T("Most used", "Cele mai folosite")),
            _ => (SortMine, Lang.T("My order", "Ordinea mea")),
        };
        button.IsChecked = true;
        SortText.Text = text;
        loading = was;
        drag.CanReorder = settings.EffectView == "list" && settings.EffectSort is not ("name" or "recent" or "most"); // the app decides those orders
    }

    /// <summary>The saved order, with effects it does not know yet placed after the one they usually follow.</summary>
    List<string> CompleteOrder(List<string>? saved)
    {
        var ids = effects.Select(e => e.Id).ToList();
        var all = (saved ?? new()).Where(ids.Contains).Distinct().ToList();
        for (int i = 0; i < ids.Count; i++)
            if (!all.Contains(ids[i])) all.Insert(i == 0 ? 0 : all.IndexOf(ids[i - 1]) + 1, ids[i]);
        return all;
    }

    void EffectClicked(object item)
    {
        (EffectList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus(); // leaves the name box, which saves the name
        EffectList.SelectedItem = item; // only plays it; Edit in its ⋮ menu opens its page
    }

    void MoveEffect(object item, object neighbour, bool after)
    {
        var (moved, next) = ((KeyEffect)item, (KeyEffect)neighbour);
        order.Remove(moved.Id);
        order.Insert(order.IndexOf(next.Id) + (after ? 1 : 0), moved.Id);
        settings.Order = order;
        SortEffects();
        QueueSave();
    }

    /// <summary>Sorts and filters again. Items.Refresh() would only redraw.</summary>
    void SortEffects()
    {
        previews.Leave();
        listed.Refresh();
        if (effect != null && animation == null && EffectList.SelectedItem == null && listed.Contains(effect)) EffectList.SelectedItem = effect; // hidden by a filter, now back
        NoEffects.Visibility = Shown(listed.IsEmpty);
    }

    void StarClicked(object s, RoutedEventArgs e) { if (effect != null) ToggleFavorite(effect); }

    void ToggleFavorite(KeyEffect starred)
    {
        starred.Favorite = !starred.Favorite;
        settings.Favorites.Remove(starred.Id);
        if (starred.Favorite) settings.Favorites.Add(starred.Id);
        if (FavoritesOnly.IsChecked == true) SortEffects(); // otherwise it stays where it is
        if (effect != null) TitleStar.IsChecked = effect.Favorite;
        QueueSave();
    }

    // ---- the ⋮ menu of an effect

    KeyEffect? menuFor;

    void MoreClicked(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement { DataContext: KeyEffect fx } button) OpenEffectMenu(fx, button);
    }

    void OpenEffectMenu(KeyEffect fx, UIElement at)
    {
        menuFor = fx;
        FavoriteMenuText.Text = fx.Favorite ? Lang.T("Remove from favorites", "Scoate de la favorite") : Lang.T("Add to favorites", "Adaugă la favorite");
        FavoriteMenuIcon.Text = fx.Favorite ? "\uE735" : "\uE734";
        EffectMenu.PlacementTarget = at;
        EffectMenu.CustomPopupPlacementCallback = (menu, target, _) => new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(target.Width - menu.Width, target.Height + 4), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) }; // under it, right edges lined up
        EffectMenu.IsOpen = true;
        FavoriteMenuItem.Focus();
    }

    void MenuFavorite(object s, RoutedEventArgs e)
    {
        EffectMenu.IsOpen = false;
        if (menuFor != null) ToggleFavorite(menuFor);
    }

    void MenuEdit(object s, RoutedEventArgs e)
    {
        EffectMenu.IsOpen = false;
        if (menuFor == null) return;
        EffectList.SelectedItem = menuFor;
        ShowPage(Page.Effect);
    }

    // ---- the city of the Weather effect

    bool otherPlaces; // the last search found more than one city
    Func<string>? searchNote; // what the search is doing or why it found nothing; stays until the next search

    void CityKeyDown(object s, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        FindCity(s, e);
        e.Handled = true;
    }

    async void FindCity(object s, RoutedEventArgs e)
    {
        var name = CityBox.Text.Trim();
        if (name.Length == 0) { CityBox.Focus(); return; }
        FindCityButton.IsEnabled = false;
        PlaceChoices.Children.Clear();
        searchNote = () => Lang.T("Looking for the city…", "Caut orașul…");
        ShowWeather();
        otherPlaces = false;
        List<WeatherPlace> found;
        try { found = await WeatherSource.Search(name); }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            searchNote = () => Lang.T("Could not reach Open-Meteo. Check the internet connection and try again.", "Nu am putut ajunge la Open-Meteo. Verifică internetul și încearcă din nou.");
            ShowWeather();
            return;
        }
        finally { FindCityButton.IsEnabled = true; }

        if (found.Count == 0)
        {
            searchNote = () => Lang.T($"No city called “{name}” was found. Try writing it another way.", $"Nu am găsit orașul „{name}”. Încearcă să-l scrii altfel.");
            ShowWeather();
            return;
        }
        PickPlace(found[0]);
        if (found.Count == 1) return;
        otherPlaces = true;
        foreach (var place in found)
        {
            var choice = new RadioButton { Content = place.Name, GroupName = "Place", IsChecked = place == found[0], Margin = new Thickness(0, 0, 6, 6) };
            choice.Checked += (_, _) => PickPlace(place);
            PlaceChoices.Children.Add(choice);
        }
        ShowWeather();
    }

    void PickPlace(WeatherPlace place)
    {
        searchNote = null;
        settings.WeatherPlace = place;
        WeatherSource.Shared.Place = place;
        CityBox.Text = place.Name;
        QueueSave();
        ShowWeather();
    }

    void ShowWeather()
    {
        var source = WeatherSource.Shared;
        string text = searchNote != null ? searchNote() : source.Place is not { } place
            ? Lang.T("Type your city and press Find. Until then the keyboard breathes slowly in blue.", "Scrie orașul și apasă Caută. Până atunci tastatura respiră încet în albastru.")
            : source.Problem ?? (source.Known is { } now
                ? Lang.T($"{place.Name}: {now.Describe()}. Updated at {now.Fetched.ToLocalTime():HH:mm}.", $"{place.Name}: {now.Describe()}. Actualizat la {now.Fetched.ToLocalTime():HH:mm}.")
                : Lang.T($"Getting the weather in {place.Name}…", $"Aflu vremea din {place.Name}…"));
        if (otherPlaces && PlaceChoices.Children.Count > 1) text += " " + Lang.T("Not the right one? Pick another:", "Nu e cel bun? Alege altul:");
        if (WeatherStatus.Text != text) WeatherStatus.Text = text;
    }

    // ---- effect settings

    void ShowColorSlots()
    {
        ColorSlots.Children.Clear();
        var owner = effect!;
        for (int i = 0; i < owner.Colors.Length; i++)
        {
            int slot = i;
            var label = owner.ColorSlots[slot].Label;
            var button = Swatch(owner.Colors[slot], label);
            button.Width = button.Height = 34;
            button.Click += (_, _) =>
            {
                if (AskColor(owner.Colors[slot]) is not { } c) return;
                owner.Colors[slot] = c;
                button.Background = KeyboardView.Solid(c);
                QueueSave();
            };
            ColorSlots.Children.Add(button);
            ColorSlots.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 22, 0) });
        }
    }

    void SpeedChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading || effect == null) return;
        player.Speed = effect.Speed = Math.Round(SpeedSlider.Value, 2);
        ShowSpeed();
        QueueSave();
    }

    void ShowSpeed() => SpeedText.Text = $"{effect!.Speed:0.0}×";

    void ResetEffect(object s, RoutedEventArgs e)
    {
        if (effect == null) return;
        player.Speed = effect.Speed = 1;
        effect.Colors = effect.DefaultColors();
        ShowPanels();
    }

    void BrightnessChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        settings.Brightness = Math.Round(BrightnessSlider.Value) / 100;
        ShowBrightness();
        QueueSave();
    }

    void ShowBrightness()
    {
        player.Brightness = (float)(BrightnessSlider.Value / 100);
        BrightnessText.Text = $"{BrightnessSlider.Value:0}%";
    }

    // ---- drawing

    int FrameIndex => Math.Max(0, Timeline.SelectedIndex);

    void KeyTouched(int key, bool erase)
    {
        if (animation == null)
        {
            (effect as IKeyReactive)?.KeyPressed(key);
            return;
        }
        SetPlaying(false);
        var frame = (Rgb[])animation.Frame(FrameIndex).Clone();
        frame[key] = erase ? Rgb.Black : paint;
        ReplaceFrame(frame);
    }

    void ReplaceFrame(Rgb[] colors, bool whole = false)
    {
        int i = FrameIndex;
        animation!.SetFrame(i, colors, whole);
        ((ListBoxItem)Timeline.Items[i]).Content = new FrameThumb(colors);
        Changed();
    }

    void SetPaint(Rgb c)
    {
        paint = c;
        CurrentColor.Background = KeyboardView.Solid(c);
        settings.Color = c.ToString();
    }

    void PickPaint(object s, RoutedEventArgs e) { if (AskColor(paint) is { } c) SetPaint(c); }

    Rgb? AskColor(Rgb start)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(start.R, start.G, start.B) };
        var owner = new System.Windows.Forms.NativeWindow();
        owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        try { return dialog.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? new Rgb(dialog.Color.R, dialog.Color.G, dialog.Color.B) : null; }
        finally { owner.ReleaseHandle(); }
    }

    void FillFrame(object s, RoutedEventArgs e) => FillWith(paint);
    void ClearFrame(object s, RoutedEventArgs e) => FillWith(Rgb.Black);

    void FillWith(Rgb c)
    {
        PushUndo();
        SetPlaying(false);
        var frame = new Rgb[Keys.Count];
        Array.Fill(frame, c);
        ReplaceFrame(frame, whole: true);
    }

    void PushUndo()
    {
        if (undo.Count >= 500) undo.Clear();
        undo.Push((animation!.Snapshot(), FrameIndex));
        UndoButton.IsEnabled = true;
    }

    void Undo(object? s, RoutedEventArgs? e)
    {
        if (animation == null || undo.Count == 0) return;
        var (frames, selected) = undo.Pop();
        animation.Restore(frames);
        FramesChanged(selected);
    }

    // ---- timeline

    void RebuildTimeline(int select)
    {
        loading = true;
        Timeline.Items.Clear();
        foreach (var frame in animation!.Snapshot()) Timeline.Items.Add(new ListBoxItem { Content = new FrameThumb(frame) });
        Timeline.SelectedIndex = Math.Clamp(select, 0, Timeline.Items.Count - 1);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => (Timeline.SelectedItem as ListBoxItem)?.BringIntoView());
        loading = false;
        UndoButton.IsEnabled = undo.Count > 0;
        UpdateFrameButtons();
    }

    void FramePicked(object s, SelectionChangedEventArgs e)
    {
        if (loading || animation == null || Timeline.SelectedIndex < 0) return;
        SetPlaying(false);
        UpdateFrameButtons();
    }

    void UpdateFrameButtons()
    {
        DeleteFrameButton.IsEnabled = PlayButton.IsEnabled = animation!.FrameCount > 1;
        MoveLeft.IsEnabled = FrameIndex > 0;
        MoveRight.IsEnabled = FrameIndex < animation.FrameCount - 1;
    }

    void SetPlaying(bool on)
    {
        if (on && !playing) player.Play(animation!, 1);
        playing = on;
        animation!.HeldFrame = on ? null : FrameIndex;
        ShowPlayButton();
    }

    void ShowPlayButton() => PlayButton.Content = playing ? Lang.T("Pause", "Pauză") : Lang.T("Play", "Redă");

    void TogglePlay(object s, RoutedEventArgs e) => SetPlaying(!playing);
    void AddFrame(object s, RoutedEventArgs e) => InsertFrame(new Rgb[Keys.Count]);
    void CopyFrame(object s, RoutedEventArgs e) => InsertFrame(animation!.Frame(FrameIndex));

    void InsertFrame(Rgb[] colors)
    {
        if (animation!.FrameCount >= Animation.MaxFrames) return;
        PushUndo();
        int at = FrameIndex + 1;
        animation.Insert(at, colors);
        FramesChanged(at);
    }

    void DeleteFrame(object s, RoutedEventArgs e)
    {
        PushUndo();
        int at = FrameIndex;
        animation!.Remove(at);
        FramesChanged(at);
    }

    void MoveFrameLeft(object s, RoutedEventArgs e) => MoveFrame(-1);
    void MoveFrameRight(object s, RoutedEventArgs e) => MoveFrame(1);

    void MoveFrame(int by)
    {
        int from = FrameIndex, to = from + by;
        if (to < 0 || to >= animation!.FrameCount) return;
        PushUndo();
        animation.Swap(from, to);
        FramesChanged(to);
    }

    void FramesChanged(int select)
    {
        RebuildTimeline(select);
        SetPlaying(false);
        Changed();
    }

    void FrameMsChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading || animation == null) return;
        animation.FrameMs = (int)FrameMsSlider.Value;
        ShowFrameMs();
        Changed();
    }

    void ShowFrameMs() => FrameMsText.Text = $"{animation!.FrameMs} ms / " + Lang.T("frame", "cadru");

    void SmoothChanged(object s, RoutedEventArgs e)
    {
        if (loading || animation == null) return;
        animation.Smooth = SmoothBox.IsChecked == true;
        Changed();
    }

    // ---- my animations

    void NewAnimation(object s, RoutedEventArgs e) => Try(Lang.T("Could not create the animation", "Nu am putut crea animația"), () =>
    {
        var a = new Animation();
        store.Save(a);
        AddToList(a);
        ShowPage(Page.Create);
        UpdateLayout();
        NameBox.Focus();
        NameBox.SelectAll();
    });

    void ImportAnimation(object s, RoutedEventArgs e)
    {
        var videos = string.Join(";", MediaImport.Videos.Select(e => "*" + e));
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Lang.T("Animations, GIFs and videos", "Animații, GIF-uri și video") + $"|*.json;*.gif;{videos}"
                + "|" + Lang.T("PrismKeys animations", "Animații PrismKeys") + " (*.json)|*.json|GIF (*.gif)|*.gif|"
                + Lang.T("Videos", "Video") + $"|{videos}",
            Title = Lang.T("Choose an animation, a GIF or a video", "Alege o animație, un GIF sau un video"),
        };
        if (dialog.ShowDialog(this) != true) return;
        if (MediaImport.Handles(dialog.FileName)) ImportMedia(dialog.FileName);
        else Try(Lang.T("Could not import", "Nu am putut importa"), () => AddToList(store.Import(dialog.FileName)));
    }

    bool importing;

    /// <summary>A GIF or video becomes a new animation; a long video takes a few seconds, so the window stays usable meanwhile.</summary>
    void ImportMedia(string file)
    {
        if (importing) return;
        importing = true;
        ImportButton.IsEnabled = false;
        var label = System.Windows.Data.BindingOperations.GetBindingBase(ImportButton, ContentProperty); // follows the language
        ImportButton.Content = Lang.T("Importing…", "Se importă…");
        Task.Run(() =>
        {
            Animation? made = null;
            string? problem = null;
            try { made = MediaImport.Load(file); }
            catch (Exception e) when (e is InvalidDataException or IOException or OutOfMemoryException or ArgumentException or NotSupportedException
                                          or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or FileFormatException)
            {
                problem = e is InvalidDataException ? e.Message : Lang.T("the file is not a GIF or video it can read.", "fișierul nu e un GIF sau video pe care îl poate citi.");
            }
            Dispatcher.BeginInvoke(() =>
            {
                importing = false;
                ImportButton.IsEnabled = true;
                if (label != null) ImportButton.SetBinding(ContentProperty, label);
                if (finished) return;
                if (made != null)
                    Try(Lang.T("Could not import", "Nu am putut importa"), () =>
                    {
                        store.Save(made);
                        AddToList(made);
                        Notify(Lang.T($"Imported: {made.FrameCount} frames.", $"Importat: {made.FrameCount} cadre."));
                    });
                else Notify(Lang.T("Could not import", "Nu am putut importa") + ": " + problem);
                UpdateStatus();
            });
        });
    }

    void AddToList(Animation a)
    {
        a.Fit(Keys.Current);
        animations.Add(a);
        ShowEmptyHint();
        AnimationList.SelectedItem = a;
        AnimationList.ScrollIntoView(a);
    }

    void ShowEmptyHint() => NoAnimations.Visibility = animations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void DeleteAnimation(object s, RoutedEventArgs e)
    {
        if (animation is { } a && ConfirmDelete(a)) Delete(a);
    }

    bool ConfirmDelete(Animation a) =>
        MessageBox.Show(this, Lang.T($"Delete the animation “{a.Name}”? Its file goes to the Recycle Bin.",
            $"Ștergi animația „{a.Name}”? Fișierul ajunge în Coșul de reciclare."), "PrismKeys",
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    void Delete(Animation a)
    {
        Try(Lang.T("Could not delete the animation", "Nu am putut șterge animația"), () =>
        {
            SaveNow(); // so the recycled file holds the latest drawing
            store.Delete(a);
            earlier.Remove(a);
            var back = earlier.LastOrDefault(x => x is KeyEffect || (x is Animation other && animations.Contains(other))); // what played before it
            if (back is Animation mine) AnimationList.SelectedItem = mine;
            else EffectList.SelectedItem = back as KeyEffect ?? effects[0];
            earlier.Remove(a);
            animations.Remove(a);
            ShowEmptyHint();
        });
    }

    void ShowFile(object s, RoutedEventArgs e)
    {
        SaveNow();
        if (animation?.Path is { } path) Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
    }

    void NameKeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        CommitName();
        Timeline.Focus();
    }

    void NameChanged(object s, RoutedEventArgs e) => CommitName();

    void CommitName()
    {
        if (animation == null || loading) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { NameBox.Text = animation.Name; return; }
        if (name == animation.Name) return;
        animation.Name = name;
        AnimationList.Items.Refresh();
        Changed();
        SaveNow();
    }

    // ---- saving

    void Changed()
    {
        dirty = animation;
        QueueSave();
    }

    void QueueSave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    void SaveNow()
    {
        saveTimer.Stop();
        Try(Lang.T("Could not save", "Nu am putut salva"), () =>
        {
            if (dirty is { } a) { store.Save(a); dirty = null; }
            if (animation != null) settings.Selected = AnimationKey(animation);
            foreach (var e in effects) settings.Effects[e.Id] = new(e.Speed, e.Colors.Select(c => c.ToString()).ToArray());
            store.SaveSettings(settings);
        });
    }

    void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or OperationCanceledException or System.Security.SecurityException)
        {
            Notify($"{what}: {(e is JsonException ? Lang.T("the file is not in the right format.", "fișierul nu are formatul potrivit.") : e.Message)}");
            UpdateStatus();
        }
    }

    void Notify(string text) => (notice, noticeUntil) = (text, DateTime.Now.AddSeconds(8));

    // ---- tray and starting with Windows

    /// <summary>Called once by the app. Started by Windows, the lights go on without a click.</summary>
    internal void Begin(bool byWindows)
    {
        tray = new Tray(Open, () => SetLive(!player.Live), Exit);
        var handle = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle(); // also while the window stays in the tray
        System.Windows.Interop.HwndSource.FromHwnd(handle).AddHook(HotkeyPressed);
        SetBrightnessKeys(settings.BrightnessKeys);
        UpdateStatus();
        if (byWindows) SetLive(true);
        if (byWindows && settings.StartInTray) ShowPreview(false);
        else Open();
    }

    internal void Open()
    {
        if (finished) return;
        ShowPreview(true);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Board.Focus();
    }

    void ShowPreview(bool on)
    {
        player.Visible = on;
        if (on) screenTimer.Start(); else screenTimer.Stop();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (tray == null || finished || !settings.CloseToTray) return;
        e.Cancel = true;
        CommitName();
        Hide();
        ShowPreview(false);
        if (!settings.TrayExplained)
        {
            settings.TrayExplained = true;
            tray.Tell(Lang.T("The app stays here, next to the clock. Click the icon to open it, right-click to exit.",
                "Aplicația rămâne aici, lângă ceas. Clic pe iconiță ca să o deschizi, clic dreapta ca să ieși."));
        }
        SaveNow();
    }

    internal void Exit()
    {
        Finish();
        Exited?.Invoke();
    }

    /// <summary>Saves, stops the lights and removes the tray icon.</summary>
    internal void Finish()
    {
        if (finished) return;
        CommitName();
        SaveNow();
        finished = true;
        screenTimer.Stop();
        statusTimer.Stop();
        SetBrightnessKeys(false);
        player.Dispose();
        liveLock?.Dispose();
        tray?.Dispose();
    }

    void ShowSettings()
    {
        loading = true;
        AutostartBox.IsChecked = StartInTrayBox.IsEnabled = Autostart.IsOn;
        StartInTrayBox.IsChecked = settings.StartInTray;
        CloseToTrayBox.IsChecked = settings.CloseToTray;
        ShowVolumeBox.IsChecked = settings.ShowVolume;
        BrightnessKeysBox.IsChecked = settings.BrightnessKeys;
        BrightnessKeysNote.Text = !settings.BrightnessKeys ? Lang.T("Off.", "Oprite.")
            : brightnessKeys ? Lang.T("Works even while the window is closed. Each press is 10%.", "Merg și cu fereastra închisă. Fiecare apăsare înseamnă 10%.")
            : Lang.T("Another program already uses these keys.", "Alt program folosește deja aceste taste.");
        (Lang.Current.Romanian ? RomanianButton : EnglishButton).IsChecked = true;
        ShowKeyboard();
        loading = false;
    }

    void LanguagePicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        CommitName();
        Lang.Current.Romanian = s == RomanianButton; // texts written in XAML follow by themselves
        settings.Language = Lang.Current.Romanian ? "ro" : "en";
        EffectList.Items.Refresh();
        ShowSort();
        SortEffects(); // names in the other language may match the search and sort differently
        RefreshCards(AnimationList);
        ShowPanels();
        ShowSettings(); // the note under the brightness keys is written here, not in XAML
        if (animation != null) ShowPlayButton();
        UpdateStatus();
        QueueSave();
    }

    void AutostartClicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        bool on = AutostartBox.IsChecked == true;
        Try(Lang.T("Could not change starting with Windows", "Nu am putut schimba pornirea cu Windows"), () => Autostart.Set(on));
        ShowSettings(); // shows what Windows really has
    }

    void StartInTrayClicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.StartInTray = StartInTrayBox.IsChecked == true;
        QueueSave();
    }

    void ShowVolumeClicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        player.ShowVolume = settings.ShowVolume = ShowVolumeBox.IsChecked == true;
        QueueSave();
    }

    void BrightnessKeysClicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.BrightnessKeys = BrightnessKeysBox.IsChecked == true;
        SetBrightnessKeys(settings.BrightnessKeys);
        ShowSettings();
        QueueSave();
    }

    // ---- Ctrl+Alt+Up and Down, for the whole system

    const int BrighterKey = 1, DarkerKey = 2;
    bool brightnessKeys; // whether Windows gave us the keys

    void SetBrightnessKeys(bool on)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        UnregisterHotKey(handle, BrighterKey);
        UnregisterHotKey(handle, DarkerKey);
        brightnessKeys = on && RegisterHotKey(handle, BrighterKey, 3, 0x26) & RegisterHotKey(handle, DarkerKey, 3, 0x28); // 3: Ctrl and Alt
        if (on && !brightnessKeys) { UnregisterHotKey(handle, BrighterKey); UnregisterHotKey(handle, DarkerKey); }
    }

    nint HotkeyPressed(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312 || (int)wParam is not (BrighterKey or DarkerKey)) return 0;
        StepBrightness((int)wParam == BrighterKey ? 10 : -10);
        handled = true;
        return 0;
    }

    /// <summary>Moves the brightness to the next ten, shows it on the keys and saves it.</summary>
    internal void StepBrightness(int by)
    {
        BrightnessSlider.Value = Math.Clamp(Math.Round(BrightnessSlider.Value / 10) * 10 + by, 0, 100);
        player.ShowLevel(BrightnessSlider.Value / 100, LevelBar.Brightness);
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool UnregisterHotKey(nint window, int id);

    void CloseToTrayClicked(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        QueueSave();
    }

    // ---- keyboard link

    void ToggleLive(object s, RoutedEventArgs e) => SetLive(!player.Live);

    void SetLive(bool on)
    {
        if (on && !player.Live)
        {
            if (AulaBusy())
            {
                Explain(Lang.T("The Aula software is open. Close it completely, including next to the clock, then start again.",
                    "Softul Aula este deschis. Închide-l complet, inclusiv din zona de lângă ceas, apoi pornește din nou."));
                return;
            }
            liveLock = new Mutex(false, "PrismKeysLive", out bool free); // the name test_key.py uses too
            if (!free)
            {
                liveLock.Dispose();
                liveLock = null;
                Explain(Lang.T("Another copy of the app or the single-key test is already using the keyboard. Close it, then start again.",
                    "Altă copie a aplicației sau testul cu o tastă folosește deja tastatura. Închide-o, apoi pornește din nou."));
                return;
            }
        }
        player.Live = on;
        if (!on) ReleaseKeyboard();
        UpdateStatus();
    }

    void ReleaseKeyboard()
    {
        liveLock?.Dispose();
        liveLock = null;
    }

    void Explain(string text)
    {
        if (IsVisible) MessageBox.Show(this, text, "PrismKeys", MessageBoxButton.OK, MessageBoxImage.Information);
        else tray?.Tell(text);
    }

    /// <summary>Whether Aula's own program is open while the lights are, or would be, on an Aula keyboard.</summary>
    bool AulaBusy() => AulaLink.VendorRunning() && (player.Connected is { } c ? c.Link is AulaLink
        : settings.Keyboard == KeyboardSearch.Automatic ? AulaLink.Present() : settings.Keyboard.StartsWith(AulaLink.KeyPrefix));

    void UpdateStatus()
    {
        if (player.Live && AulaBusy())
        {
            player.Live = false;
            ReleaseKeyboard();
            Notify(Lang.T("Stopped: the Aula software was opened.", "Oprit: s-a deschis softul Aula."));
            if (!IsVisible) tray?.Tell(Lang.T("The animation stopped because the Aula software was opened.", "Animația s-a oprit, pentru că s-a deschis softul Aula."));
        }
        bool live = player.Live;
        LiveButton.Content = live ? Lang.T("Stop", "Oprește") : Lang.T("Start on keyboard", "Pornește pe tastatură");
        LiveButton.Background = (Brush)FindResource(live ? "RaisedOver" : "Accent");
        LiveButton.Foreground = (Brush)FindResource(live ? "Text" : "OnAccent");
        var (text, color) = !live ? (Lang.T("On screen only", "Doar pe ecran"), new Rgb(0x7C, 0x80, 0x87))
            : player.Link == LinkState.Sending ? (player.Connected is { } on ? Lang.T("Running on ", "Rulează pe ") + on.Found.Name : Lang.T("Running on the keyboard", "Rulează pe tastatură"), new Rgb(0x5B, 0xD1, 0x6E))
            : (UsbLink.InTheWay(settings.Keyboard) is { } program ? Lang.T($"Close {program} to play on the keyboard", $"Închide {program} ca să ruleze pe tastatură")
                : Lang.T("Looking for the keyboard…", "Caut tastatura…"), new Rgb(0xF2, 0xB7, 0x2F));
        StatusText.Text = notice != null && DateTime.Now < noticeUntil ? notice : text;
        if (WeatherRow.IsVisible) ShowWeather(); // the weather arrives in the background
        StatusText.ToolTip = StatusText.Text;
        StatusDot.Fill = KeyboardView.Solid(color);
        tray?.Update(live, text);
    }

    // ---- window

    void UpdateScreen()
    {
        if (WindowState == WindowState.Minimized) return;
        player.CopyShown(shown);
        if (StagePage.Visibility == Visibility.Visible) Board.Show(shown);
        if (SettingsPage.Visibility == Visibility.Visible) KeyboardPicture.Show(shown);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = 1; // dark title bar; ignored by Windows versions that lack it
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi")]
    static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            if (!drag.Dragging && page == Page.Effect) { ShowPage(Page.Effects); e.Handled = true; }
            drag.Cancel();
        }
        if (e.Key == System.Windows.Input.Key.Enter && page == Page.Effects && EffectList.IsKeyboardFocusWithin && EffectList.SelectedItem != null)
        {
            ShowPage(Page.Effect);
            e.Handled = true;
        }
        bool openMenu = e.Key == System.Windows.Input.Key.Apps || e.Key == System.Windows.Input.Key.System && e.SystemKey == System.Windows.Input.Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift;
        if (openMenu && page == Page.Effects && EffectList.SelectedItem is KeyEffect chosen && EffectList.ItemContainerGenerator.ContainerFromItem(chosen) is ListBoxItem row)
        {
            OpenEffectMenu(chosen, Inside<Button>(row).FirstOrDefault() is { } more ? more : row); // the menu key opens it from the keyboard
            e.Handled = true;
        }
        if (page == Page.Create && animation != null && Keyboard.FocusedElement is not TextBox) EditorShortcut(e);
        if (e.Handled || e.OriginalSource != Board) return;
        // Someone is trying out the effect: only Tab and Alt combinations such as Alt+F4 still reach the window
        bool menuKey = e.Key == System.Windows.Input.Key.System
            && e.SystemKey is System.Windows.Input.Key.F10 or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt;
        e.Handled = menuKey || e.Key is not (System.Windows.Input.Key.Tab or System.Windows.Input.Key.System);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1 && page == Page.Effect) ShowPage(Page.Effects); // the mouse's back button
    }

    /// <summary>After a click the keys go to the board, so arrows, Space or Enter do not work the thing just clicked.</summary>
    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (StagePage.Visibility != Visibility.Visible || FocusManager.GetFocusedElement(this) is TextBox || Timeline.IsKeyboardFocusWithin) return;
            Board.Focus();
        });
    }

    void EditorShortcut(KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Undo(null, null);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Space && Keyboard.FocusedElement is not (Button or CheckBox) && animation!.FrameCount > 1)
        {
            SetPlaying(!playing);
            e.Handled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Exit();
    }
}
