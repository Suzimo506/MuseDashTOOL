using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using MdModManager.Services;
using System;

namespace MdModManager.Views;

public partial class WelcomeView : UserControl
{
    public WelcomeView()
    {
        try
        {
            InitializeComponent();
            SponsorMotion.Highlight(SupportLink);
            SponsorMotion.DropBanner(SupportBanner, 0, "#792E55", "#74274C");
            SponsorMotion.DropBanner(StarBanner, 70, "#432842", "#4E2D50");
            RuntimeLog.Write("WelcomeView", "欢迎页视图已创建。");
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("WelcomeView", $"欢迎页视图创建失败：{ex}");
            Content = new TextBlock
            {
                Text = I18nService.Instance["Main_WelcomeError"],
                Margin = new Avalonia.Thickness(24)
            };
        }
    }
}
