using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrayLight.Models;
using TrayLight.Resources;
using TrayLight.Services;
using TrayLight.Services.Actions;
using TrayLight.Services.Configuration;
using TrayLight.ViewModels;
using Xunit;

namespace TrayLight.Tests.Actions;

public class InfoItemActionTests
{
    [Theory]
    [InlineData(InfoItemType.ComputerName, ShortcutActionType.Url)]
    [InlineData(InfoItemType.OsVersion, ShortcutActionType.App)]
    [InlineData(InfoItemType.LastReboot, ShortcutActionType.Command)]
    [InlineData(InfoItemType.StorageUsed, ShortcutActionType.Url)]
    [InlineData(InfoItemType.NetworkInfo, ShortcutActionType.Url)]
    [InlineData(InfoItemType.SerialNumber, ShortcutActionType.Url)]
    [InlineData(InfoItemType.IntuneSync, ShortcutActionType.Url)]
    public async Task Activate_CustomAction_UsesSharedExecutorWithoutReplacingTileData(
        InfoItemType type, ShortcutActionType actionType)
    {
        var source = CreateSource(type, actionType);
        using var config = new ConfigurationService(source);
        config.Load();
        var executor = new RecordingExecutor();
        using var popup = new TrayPopupViewModel(config, new FakeSystemInfo(), executor, new FakeLogoService());
        var tile = Assert.Single(popup.InfoItems);
        var value = tile.Value;
        var secondLine = tile.ValueSecondLine;

        Assert.True(tile.IsClickable);
        tile.ActivateCommand.Execute(null);
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(tile.ClickCommand).ExecutionTask!;

        var action = Assert.Single(executor.Executed);
        Assert.Equal(actionType, action.ActionType);
        Assert.Equal("https://example.com/?device={{ComputerName}}", action.Action);
        Assert.Equal("Device details", action.Title);
        Assert.True(action.RequiresConfirmation);
        Assert.Equal("Open details?", action.ConfirmationMessage);
        Assert.Equal(value, tile.Value);
        Assert.Equal(secondLine, tile.ValueSecondLine);
        Assert.DoesNotContain(Strings.TooltipClickToCopy, tile.ValueTooltip);
        Assert.DoesNotContain(Strings.TooltipClickToSyncNow, tile.ValueTooltip);
    }

    [Fact]
    public void Reload_BuiltInAction_RestoresOriginalClickBehavior()
    {
        var source = CreateSource(InfoItemType.OsVersion, ShortcutActionType.Url);
        using var config = new ConfigurationService(source);
        config.Load();
        using var popup = new TrayPopupViewModel(
            config, new FakeSystemInfo(), new RecordingExecutor(), new FakeLogoService());
        Assert.IsAssignableFrom<IAsyncRelayCommand>(Assert.Single(popup.InfoItems).ClickCommand);

        source.Set("InfoItems\\OsVersion", "ActionType", "default");
        config.Load();

        var tile = Assert.Single(popup.InfoItems);
        Assert.IsType<RelayCommand>(tile.ClickCommand);
        Assert.Contains(Strings.TooltipClickToCopy, tile.ValueTooltip);
    }

    [Fact]
    public async Task Activate_WhileActionIsRunning_DoesNotExecuteTwice()
    {
        using var config = new ConfigurationService(CreateSource(InfoItemType.OsVersion, ShortcutActionType.Url));
        config.Load();
        var completion = new TaskCompletionSource<ActionResult>();
        var executor = new RecordingExecutor { Result = completion.Task };
        using var popup = new TrayPopupViewModel(config, new FakeSystemInfo(), executor, new FakeLogoService());
        var tile = Assert.Single(popup.InfoItems);

        tile.ActivateCommand.Execute(null);
        tile.ActivateCommand.Execute(null);
        completion.SetResult(ActionResult.Ok());
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(tile.ClickCommand).ExecutionTask!;

        Assert.Single(executor.Executed);
    }

    private static InMemoryRegistrySource CreateSource(InfoItemType type, ShortcutActionType actionType)
    {
        var subkey = $"InfoItems\\{type}";
        return new InMemoryRegistrySource()
            .Set(subkey, "Position", 0)
            .Set(subkey, "Title", "Device details")
            .Set(subkey, "ActionType", actionType.ToString())
            .Set(subkey, "Action", "https://example.com/?device={{ComputerName}}")
            .Set(subkey, "RequiresConfirmation", 1)
            .Set(subkey, "ConfirmationMessage", "Open details?");
    }

    private sealed class RecordingExecutor : IActionExecutor
    {
        public List<ShortcutConfig> Executed { get; } = new();
        public Task<ActionResult> Result { get; init; } = Task.FromResult(ActionResult.Ok());

        public bool IsVisible(ShortcutConfig config) => true;

        public Task<ActionResult> ExecuteAsync(ShortcutConfig config, CancellationToken cancellationToken = default)
        {
            Executed.Add(config);
            return Result;
        }
    }

    private sealed class FakeSystemInfo : ISystemInfoService
    {
        public string MachineName => "TEST-PC";
        public string UserName => "Test User";
        public string OsVersion => "Windows 11 Enterprise";
    }

    private sealed class FakeLogoService : ILogoService
    {
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public string ResolvedLogoPath => string.Empty;
        public void Refresh() { }
    }
}
