using System.Text;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWDvarTests
{
    [Fact]
    public void DistinguishesFallbacksFromOrdinaryWritesAndPreservesSource()
    {
        const string source = """
            main() {
                // setDvar("hidden", 42);
                if (getDvar("mode") == "") {
                    /* initial */ setDvar("MODE", -1);
                }
                if (getDvar("other") == "") setDvar("mode", 1);
                setDvar("mode", getDvarInt("another") + 2);
                setDvar("key_" + level.id, 3);
                maps\test::setDvar("local", 1);
            }
            """;
        var uses = WaWDvars.Read("maps/test.gsc", source).ToList();
        Assert.Equal(6, uses.Count);
        var fallback = Assert.Single(uses, u => u.IsDefault);
        Assert.Equal("MODE", fallback.Name);
        Assert.Equal(4, fallback.Line);
        Assert.Equal("-1", fallback.Value);
        Assert.Equal(source.Replace("-1", "2.5"), WaWDvars.Replace(source, fallback, "2.5"));
        Assert.Throws<InvalidDataException>(() => WaWDvars.Replace(source, fallback, "1+1"));
        Assert.Throws<InvalidOperationException>(() => WaWDvars.Replace(source.Replace("-1", "0"), fallback, "5"));
        Assert.False(uses.Single(u => u.Name == "another").Editable);
        Assert.False(uses.Single(u => u.Value?.Contains("getDvarInt") == true).Editable);
    }

    [Fact]
    public void KeepsDeveloperSectionsAndClientPairsAtOriginalOffsets()
    {
        const string source = "main(){\r\n/# self setClientDvars(\"a\", true, \"b\", \"two\"); #/\r\n}\0\0";
        var uses = WaWDvars.Read("menu.csc", source).ToArray();
        Assert.Equal(2, uses.Length);
        Assert.All(uses, u => Assert.True(u.Disabled && u.Line == 2 && u.Editable));
        Assert.Equal(source.IndexOf("\"b\"", StringComparison.Ordinal) + 1, uses[1].Offset);
        Assert.Equal(source.Replace("two", "new text"), WaWDvars.Replace(source, uses[1], "new text"));
        Assert.Throws<InvalidDataException>(() => WaWDvars.Replace(source, uses[0], "1"));
        Assert.Throws<InvalidDataException>(() => WaWDvars.Replace(source, uses[1], "a\"; bad();"));
    }

    [Fact]
    public void IgnoresBinaryAndNeverEditsAnInvalidScript()
    {
        Assert.Empty(WaWDvars.Read("file.bin", "set a 1"));
        Assert.Empty(WaWDvars.Read("file.cfg", "set a 1\0set b 2"));
        Assert.DoesNotContain(WaWDvars.Read("test.gsc", "main(){setDvar(\"a\",1);"), u => u.Editable);
        Assert.DoesNotContain(WaWDvars.Read("test.gsc", "main(){self setClientDvars(\"a\",1,\"b\");}"), u => u.Editable);
    }

    [Fact]
    public void ReadsConfigCommandsAndOnlyChangesOneValue()
    {
        const string cfg = "/* set no 0 */ SETA x \"foo;bar\"; set x 15 // set no 0\r\nreset x;toggle y;devgui_dvar \"Test menu\" z\nset t several words";
        var uses = WaWDvars.Read("default.CFG", cfg).ToArray();
        Assert.Equal(new[] { "x", "x", "x", "y", "z", "t" }, uses.Select(u => u.Name));
        Assert.Equal("foo;bar", uses[0].Value);
        Assert.Equal(2, uses[4].Line);
        Assert.Equal(cfg.Replace("15", "\"new value\""), WaWDvars.Replace(cfg, uses[1], "new value"));
        Assert.All(uses.Skip(2), u => Assert.False(u.Editable));
        Assert.Throws<InvalidDataException>(() => WaWDvars.Replace(cfg, uses[1], "1; reset x"));
        Assert.Empty(WaWDvars.Read("file.cfg", "set bad \"missing quote"));
        Assert.Empty(WaWDvars.Read("file.cfg", "dvar_int incomplete 1 0"));
        Assert.Equal(1, Assert.Single(WaWDvars.Read("file.cfg", "set x /* comment\n */ 1")).Line);
    }

    [Theory]
    [InlineData("dvar_int x 1 -2 5", "-2", "1.5")]
    [InlineData("dvar_float x 1 0 2", "1.75", "2.1")]
    [InlineData("dvar_bool x 1", "0", "3")]
    public void EnforcesDeclaredTypesAndBounds(string source, string good, string bad)
    {
        var use = Assert.Single(WaWDvars.Read("dev.cfg", source));
        Assert.True(use.IsDefault);
        Assert.Equal(good, Assert.Single(WaWDvars.Read(use.File, WaWDvars.Replace(source, use, good))).Value);
        Assert.Throws<InvalidDataException>(() => WaWDvars.Replace(source, use, bad));
    }

    [Fact]
    public void CatalogPreservesSeparateRegistrationsAndUnknownDefaults()
    {
        const string json = """
            {"target":"mp","schema_version":1,"program":"test","entry_count":4,"entries":[
              {"name":"a","type":"int","raw_default":18446744073709551615,"registration_call":"0x1"},
              {"name":"a","type":"float","raw_default":1065353216,"registration_call":"0x2"},
              {"name":"b","type":"enum","raw_default":1,"enum_values":["off","on"],"registration_call":"0x3"},
              {"name":"c","type":"string","raw_default":1234,"registration_call":"0x4"}
            ]}
            """;
        static WaWDvarCatalog Parse(string data) => WaWDvarCatalog.Read(new MemoryStream(Encoding.UTF8.GetBytes(data)));
        var catalog = Parse(json);
        Assert.Equal("MP", catalog.Target);
        Assert.Equal(new string?[] { "-1", "1", "on", null }, catalog.Registrations.Select(u => u.Value));
        Assert.All(catalog.Registrations, u => Assert.False(u.Editable));
        Assert.Throws<InvalidDataException>(() => Parse(json.Replace("count\":4", "count\":5")));
        Assert.Throws<InvalidDataException>(() => Parse(json.Replace("version\":1", "version\":2")));
    }
}
