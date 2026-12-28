namespace WushiZip.App;

internal sealed class FilePasswordPage : ContentPage
{
    public FilePasswordPage(string name, string? previous, Action<string?> save)
    {
        Title = "单独解压密码";
        var password = new Entry
        {
            Text = previous, Placeholder = "留空使用主页的解压设置", IsPassword = true,
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, ReturnType = ReturnType.Done
        };
        var reveal = new Button { Text = "显示密码" };
        reveal.Clicked += (_, _) =>
        {
            password.IsPassword = !password.IsPassword;
            reveal.Text = password.IsPassword ? "显示密码" : "隐藏密码";
        };
        var apply = new Button { Text = "应用到此文件", BackgroundColor = Color.FromArgb("#525EDA"), TextColor = Colors.White };
        var clear = new Button { Text = "改用主页设置" };
        async Task CommitAsync(string? value)
        {
            if (!apply.IsEnabled) return;
            apply.IsEnabled = clear.IsEnabled = false;
            save(value);
            password.Text = null;
            await Navigation.PopAsync();
        }
        apply.Clicked += async (_, _) => await CommitAsync(password.Text);
        clear.Clicked += async (_, _) => await CommitAsync(null);
        password.Completed += async (_, _) => await CommitAsync(password.Text);
        Content = new ScrollView { Content = new VerticalStackLayout
        {
            Padding = 20, Spacing = 12,
            Children =
            {
                new Label { Text = name, FontSize = 18, FontAttributes = FontAttributes.Bold },
                new Label { Text = "单独密码优先于 ENC 密码和统一密码。同组分卷只需设置一次。移除文件后会清除该设置。" },
                password, reveal, PasswordShelfPage.Link(this, password), apply, clear
            }
        } };
    }
}
