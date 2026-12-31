using System.Configuration;

namespace Call_of_Duty_FastFile_Editor.Properties;

internal sealed partial class Settings
{
    [UserScopedSetting, DefaultSettingValue("False")]
    public bool KeepZoneFile
    {
        get => (bool)this[nameof(KeepZoneFile)];
        set => this[nameof(KeepZoneFile)] = value;
    }
}
