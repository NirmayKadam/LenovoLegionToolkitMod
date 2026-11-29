using System;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Every notification type can be shown. Extreme mode's had no case in two of the lists, so showing it threw and the
/// notification was silently lost. The real lists and the app's resources are used.
/// </summary>
public class NotificationMappingTests
{
    [Fact]
    public void EveryNotificationType_HasItsSetting_ItsText_AndItsIcon()
    {
        var store = new NotificationSettings.NotificationSettingsStore();

        foreach (var type in Enum.GetValues<NotificationType>())
        {
            var error = Record.Exception(() =>
            {
                _ = NotificationsManager.IsAllowed(type, store);
                _ = NotificationsManager.Text(type, "x");
                _ = NotificationsManager.GetDefaultSymbol(type);
                _ = NotificationsManager.GetDefaultOverlaySymbol(type);
            });

            Assert.True(error is null, $"{type}: {error?.Message}");
        }
    }

    [Fact]
    public void ExtremeMode_FollowsThePowerModeSetting_LikeTheOtherModes()
    {
        var store = new NotificationSettings.NotificationSettingsStore();

        store.Notifications.PowerMode = true;
        Assert.True(NotificationsManager.IsAllowed(NotificationType.PowerModeExtreme, store));
        store.Notifications.PowerMode = false;
        Assert.False(NotificationsManager.IsAllowed(NotificationType.PowerModeExtreme, store));
        Assert.Equal("Extreme", NotificationsManager.Text(NotificationType.PowerModeExtreme, "Extreme"));
    }

    /// <summary>
    /// The text is built from the message's arguments exactly as the app passes them (the message's <c>Args</c>
    /// array). The tests above passed a plain string, so they never saw that the array was printed as
    /// "System.Object[]" (Fn+Q showed that instead of the power mode, from 2.36.26.0).
    /// </summary>
    [Theory]
    [InlineData(NotificationType.PowerModeQuiet, "Quiet")]
    [InlineData(NotificationType.PowerModeBalance, "Balance")]
    [InlineData(NotificationType.PowerModePerformance, "Performance")]
    [InlineData(NotificationType.PowerModeExtreme, "Extreme")]
    [InlineData(NotificationType.PowerModeGodMode, "Custom")]
    [InlineData(NotificationType.RefreshRate, "144 Hz")]
    [InlineData(NotificationType.GameProfileOn, "Witcher 3: game profile on.")]
    public void TheTextFromARealMessage_ShowsItsValue(NotificationType type, string value)
    {
        var message = new NotificationMessage(type, value);

        Assert.Equal(value, NotificationsManager.Text(message.Type, message.Args));
    }

    [Fact]
    public void NoNotification_ShowsAnArraysTypeName()
    {
        foreach (var type in Enum.GetValues<NotificationType>())
        {
            var message = new NotificationMessage(type, "value");
            var text = NotificationsManager.Text(message.Type, message.Args);

            Assert.DoesNotContain("System.Object", text);
        }
    }
}
