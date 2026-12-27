using WushiZip.Core;

namespace WushiZip.App;

internal sealed class ZipEncodingPicker : Picker
{
    public ZipEncodingPicker()
    {
        Title = "ZIP 密码编码";
        foreach (var option in ZipPasswordEncoding.Choices) Items.Add(Title + " · " + option.Name);
        SelectedIndex = 0;
    }

    public int CodePage => SelectedIndex < 0 ? ZipPasswordEncoding.Default : ZipPasswordEncoding.Choices[SelectedIndex].CodePage;
}
