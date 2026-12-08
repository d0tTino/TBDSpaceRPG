using System.Net.Http;
using SystemHttpClient = System.Net.Http.HttpClient;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

using Godot;

public partial class McpClient : Control
{
    [Export] public string Endpoint = "http://localhost:8002/mcp";

    public override void _Ready()
    {
        if (ProjectSettings.HasSetting("application/mcp_endpoint"))
        {
            var cfg = ProjectSettings.GetSetting("application/mcp_endpoint");
            if (cfg.VariantType == Variant.Type.StringName)
                Endpoint = ((StringName)cfg).ToString();
            else if (cfg.VariantType == Variant.Type.String)
                Endpoint = (string)cfg;
        }

        var dock = GetNodeOrNull<Button>("VBox/DockButton");
        var upgrade = GetNodeOrNull<Button>("VBox/UpgradeButton");
        var relaunch = GetNodeOrNull<Button>("VBox/RelaunchButton");
        if (dock != null) dock.Pressed += () => _ = SendCommand("Dock Ship");
        if (upgrade != null) upgrade.Pressed += () => _ = SendCommand("Ship/Upgrade");
        if (relaunch != null) relaunch.Pressed += () => _ = SendCommand("Ship/Relaunch");
        var label = GetNodeOrNull<Label>("VBox/UpgradeLabel");
        var toggle = GetNodeOrNull<CheckButton>("VBox/ShowUpgradesToggle");
        if (toggle != null && label != null)
            toggle.Toggled += (toggled) => label.Visible = toggled;
    }

    public async Task SendCommand(string menuPath)
    {
        var payload = new
        {
            method = "execute_menu_item",
            @params = new { menuPath },
            id = System.Guid.NewGuid().ToString()
        };
        var json = JsonSerializer.Serialize(payload);
        var req = new HttpRequest();
        AddChild(req);
        var err = req.Request(Endpoint, new string[] { "Content-Type: application/json" }, Godot.HttpClient.Method.Post, json);
        if (err != Error.Ok)
        {
            LogError($"Request failed: {err}");
            req.QueueFree();
            return;
        }
        var signalData = await ToSignal(req, HttpRequest.SignalName.RequestCompleted);
        var statusCode = (long)signalData[1];
        if (statusCode != 200)
        {
            string bodyText = string.Empty;
            if (signalData.Length >= 4)
                bodyText = Encoding.UTF8.GetString(signalData[3].AsByteArray());
            var msg = $"HTTP error {statusCode}: {bodyText}";
            LogError(msg);
        }
        req.QueueFree();
    }

    partial void LogErrorExtra(string message);

    private void LogError(string message)
    {
        GD.PrintErr(message);
        _ = SendTelemetry(message);
        LogErrorExtra(message);
    }

    private static async Task SendTelemetry(string message)
    {
        try
        {
            using var client = new SystemHttpClient();
            var json = JsonSerializer.Serialize(new { type = "godot_error", message });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            await client.PostAsync("http://localhost:8090/event", content);
        }
        catch (System.Exception e)
        {
            GD.PrintErr($"Failed to send telemetry: {e.Message}");
        }
    }
}
