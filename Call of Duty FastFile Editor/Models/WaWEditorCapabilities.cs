using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Models;

/// <summary>Platform support is an upper bound. Each viewer also requires a verified record.</summary>
internal readonly record struct WaWEditorCapabilities(Platform? Target)
{
    public static WaWEditorCapabilities For(FastFile? file) => new(file is not { IsCod5File: true } ? null :
        file.IsPC ? Platform.PC : file.IsWii ? Platform.Wii : file.IsXbox360 ? Platform.Xbox360 : Platform.PS3);

    public bool ScriptTools => Target != null;
    public bool ConsoleDefinitions => Target is Platform.PS3 or Platform.Xbox360;
    public bool Ps3Layout => Target == Platform.PS3;
    public bool FixedLayout => Target is Platform.Xbox360 or Platform.PC or Platform.Wii;

    public bool HasViewer(string type) => type switch
    {
        "rawfile" or "localize" or "stringtable" or "xmodel" or "weapon" or "sound" or "xanim" or "fx" => Target != null,
        "menufile" or "techset" or "material" => Target != null,
        "image" or "gfx_map" or "com_map" or "game_map_sp" or "game_map_mp"
            or "col_map_sp" or "col_map_mp" or "map_ents" => Target is Platform.PS3 or Platform.PC or Platform.Wii,
        "physpreset" => Target is Platform.PS3 or Platform.PC or Platform.Wii,
        "destructibledef" or "physconstraints" or "font" or "packindex" or "snddriverglobals" or "lightdef" or "impactfx" => Target is Platform.PS3 or Platform.Wii,
        "menu"
            or "xmodelpieces" or "loaded_sound" or "vertexshader" or "pixelshader"
            => Target == Platform.PS3,
        _ => false
    };
}
