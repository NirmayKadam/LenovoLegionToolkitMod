using static LenovoLegionToolkit.Lib.Settings.IntegrationsSettings;

namespace LenovoLegionToolkit.Lib.Settings;

public class IntegrationsSettings : AbstractSettings<IntegrationsSettingsStore>
{
    private const string FILE_NAME = "integrations.json";

    public IntegrationsSettings() : base(FILE_NAME) { }

    /// <summary>Keeps the file in <paramref name="folder"/>, so tests never touch the real settings.</summary>
    internal IntegrationsSettings(string folder) : base(FILE_NAME, folder) { }

    public class IntegrationsSettingsStore
    {
        public bool HWiNFO { get; set; }

        public bool CLI { get; set; }
    }
}
