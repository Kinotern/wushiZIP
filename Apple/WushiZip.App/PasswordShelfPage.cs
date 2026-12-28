using WushiZip.Core;

namespace WushiZip.App;

internal sealed class PasswordShelfPage : ContentPage
{
    private const string StorageKey = "wushizip.archive-passwords.v1";
    private readonly PasswordShelf shelf = new(() => SecureStorage.Default.GetAsync(StorageKey), data => SecureStorage.Default.SetAsync(StorageKey, data));
    private readonly CollectionView list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Label status = new() { Text = "正在打开系统钥匙串…" };
    private readonly Button undo = new() { Text = "撤销删除", IsEnabled = false };
    private readonly Grid layout = new() { Padding = 16, RowSpacing = 8, RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) } };
    private bool loaded;
    public PasswordShelfPage(Entry target)
    {
        Title = "密码本";
        var save = new Button { Text = "将输入框的密码存入钥匙串" };
        var use = new Button { Text = "填入所选密码" };
        var remove = new Button { Text = "删除所选" };
        var all = new Button { Text = "全选" };
        list.ItemTemplate = new DataTemplate(() =>
        {
            var label = new Label { Padding = 12, FontSize = 17 };
            label.SetBinding(Label.TextProperty, static (string name) => name);
            var group = new VisualStateGroup { Name = "CommonStates" };
            group.States.Add(new VisualState { Name = "Normal" });
            group.States.Add(new VisualState { Name = "Selected", Setters = { new Setter { Property = BackgroundColorProperty, Value = Color.FromArgb("#526280EC") } } });
            VisualStateManager.SetVisualStateGroups(label, new VisualStateGroupList { group });
            return label;
        });
        list.SelectionChanged += (_, e) =>
        {
            use.IsEnabled = e.CurrentSelection.Count == 1;
            remove.IsEnabled = e.CurrentSelection.Count > 0;
            all.Text = e.CurrentSelection.Count > 0 && e.CurrentSelection.Count == shelf.Names.Length ? "取消全选" : "全选";
        };
        all.Clicked += (_, _) => list.UpdateSelectedItems(list.SelectedItems.Count == shelf.Names.Length ? [] : shelf.Names.Cast<object>().ToList());
        save.IsEnabled = !string.IsNullOrEmpty(target.Text);
        save.Clicked += async (_, _) => await Run(async () =>
        {
            var name = await DisplayPromptAsync("保存密码", "输入便于识别的名称", "保存", "取消", maxLength: 80);
            if (name != null) await shelf.AddAsync(name, target.Text ?? "");
        });
        use.IsEnabled = remove.IsEnabled = false;
        use.Clicked += async (_, _) =>
        {
            if (list.SelectedItems is not [string name]) return;
            target.Text = shelf.Get(name);
            await Navigation.PopAsync();
        };
        remove.Clicked += async (_, _) => await Run(() => shelf.RemoveAsync(list.SelectedItems.Cast<string>().ToArray()));
        undo.Clicked += async (_, _) => await Run(shelf.UndoAsync);
        layout.Add(status, 0, 0); layout.Add(save, 0, 1); layout.Add(list, 0, 2);
        layout.Add(new HorizontalStackLayout { Spacing = 6, Children = { all, remove, undo } }, 0, 3);
        layout.Add(use, 0, 4); Content = layout;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!loaded) await Run(async () => { await shelf.LoadAsync(); loaded = true; });
    }
    private async Task Run(Func<Task> action)
    {
        layout.IsEnabled = false;
        try
        {
            await action();
            list.UpdateSelectedItems([]); list.ItemsSource = shelf.Names; undo.IsEnabled = shelf.CanUndo;
            status.Text = $"共 {shelf.Names.Length} 项 · 选择一项填入，删除后可在本页撤销。";
        }
        catch (Exception ex) { status.Text = "钥匙串操作失败：" + ex.Message; }
        finally { layout.IsEnabled = loaded; }
    }

    public static Button Link(ContentPage owner, Entry target, string title = "密码本")
    {
        var button = new Button { Text = title, FontSize = 14, CornerRadius = 9, BackgroundColor = Color.FromArgb("#E8EAF3"), TextColor = Color.FromArgb("#303750") };
        button.Clicked += async (_, _) => await owner.Navigation.PushAsync(new PasswordShelfPage(target));
        return button;
    }
}
