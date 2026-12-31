using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class GscFormatterTests
{
    [Fact]
    public void ReflowsIncludesFunctionsAndLoops()
    {
        const string source = "#include maps\\mp\\_utility;#include util;main(){for(i=0;i<3;i++){self thread run(i,-1);}}run(i,x){}";
        const string expected = "#include maps\\mp\\_utility;\n#include util;\n\nmain()\n{\n" +
            "\tfor (i = 0; i < 3; i++)\n\t{\n\t\tself thread run(i, -1);\n\t}\n}\n\nrun(i, x)\n{\n}";
        Assert.Equal(expected, GscFormatter.Format(source));
        Assert.Equal(expected, GscFormatter.Format(expected));
    }

    [Fact]
    public void KeepsCommentsAndEscapedStringsIntact()
    {
        const string literal = "\"a\\\"; // } /* \\\\\"";
        string source = "f(){// };\r\nx=" + literal + ";/* ;{} */y--;}";
        var result = GscFormatter.Format(source);
        Assert.Contains("// };\r\n\tx = " + literal + ";", result);
        Assert.Contains("/* ;{} */ y--;", result);
        Assert.Equal(result, GscFormatter.Format(result));
    }

    [Fact]
    public void KeepsScriptReferencesAndDeveloperBlocks()
    {
        const string source = "f(){/#cb=maps\\a::run;self [[cb]](&\"TEXT\",%idle);#/}";
        var result = GscFormatter.Format(source);
        Assert.Contains("cb = maps\\a::run;", result);
        Assert.Contains("self [[cb]](&\"TEXT\", %idle);", result);
        Assert.Equal(result, GscFormatter.Format(result));
    }

    [Theory]
    [InlineData("f(){x=\"unclosed;}")]
    [InlineData("f(){/* unclosed")]
    public void RejectsUnterminatedTokens(string source) =>
        Assert.ThrowsAny<Exception>(() => GscFormatter.Format(source));
}
