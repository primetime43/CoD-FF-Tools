using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class GscFormatterTests
{
    [Fact]
    public void CompressKeepsStringContentsAndExecutableDeveloperSections()
    {
        const string literal = "\"A + B, C = D \\\" // /* /# #/\"";
        string source = "#include maps\\mp\\x;\r\nf() {\r\n /# print( " + literal + " ); // note\r\n #/\r\n}";
        string compressed = GscFormatter.Compress(source);
        Assert.Equal("#include maps\\mp\\x;f(){/#print(" + literal + ");#/}", compressed);
        Assert.Equal(compressed, GscFormatter.Compress(compressed));
        Assert.Equal(compressed, GscFormatter.Compress(GscFormatter.Format(source)));
    }

    [Fact]
    public void RemoveOnlyCommentsAndPreserveLineNumbers()
    {
        const string source = "x/* block */y; // line\r\n/#a();/*\r\nb*/c();#/\r\nprint(\"http://x\");";
        Assert.Equal("x y; \r\n/#a();\r\nc();#/\r\nprint(\"http://x\");", GscFormatter.RemoveComments(source));
    }

    [Fact]
    public void CompressionProtectsSeparateOperatorsAndDirectiveLines()
    {
        const string code = "#define LIMIT 10\nf(){ x = a + +b; y = c - -d; wait .5; i ++; }";
        Assert.Equal("#define LIMIT 10\nf(){x=a+ +b;y=c- -d;wait.5;i++;}", GscFormatter.Compress(code));
        Assert.Equal("a/ *b", GscFormatter.Compress("a / *b"));
        Assert.Equal("a/ /b", GscFormatter.Compress("a / /b"));
        Assert.Equal("a+ +b", GscFormatter.Compress("a+/**/+b"));
        Assert.Equal("set a \"a + b\"\r\nset b 2", GscFormatter.Compress(" set  a \"a + b\" // note\r\nset b  2", true));
    }

    [Fact]
    public void CheckStructureMatchesDelimiterOrderAndIgnoresQuotedTextAndComments()
    {
        GscFormatter.CheckStructure("f(){/#print(\"}\"); /* [ */#/} // )");
        Assert.Contains("Line 2", Assert.Throws<FormatException>(() => GscFormatter.CheckStructure("f(){\n([)]}")).Message);
        Assert.Throws<FormatException>(() => GscFormatter.CheckStructure("/#f(){}"));
        Assert.Throws<FormatException>(() => GscFormatter.CheckStructure("f(){}#/"));
        Assert.Throws<FormatException>(() => GscFormatter.RemoveComments("x=1; /*"));
        Assert.Throws<FormatException>(() => GscFormatter.Compress("print(\"oops);"));
    }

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
