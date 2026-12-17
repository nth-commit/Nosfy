using System.Linq;
using MiniDsl.LanguageServer;
using MiniDsl.LanguageServer.Features;
using Xunit;

namespace Nosfy.LanguageServer.Tests
{
    /// <summary>The semantic token of each word of a line, from the nodes around it.</summary>
    public class HighlightTests
    {
        [Theory]
        [InlineData("forbid base System.Exception", "forbid:keyword base:keyword System:type .:operator Exception:type")]
        [InlineData("forbid reference base(System.Exception)|class", "forbid:keyword reference:keyword base:function (:operator System:type .:operator Exception:type ):operator |:operator class:type")]
        [InlineData("forbid modifier static", "forbid:keyword modifier:keyword static:modifier")]
        [InlineData("forbid access private_protected|public", "forbid:keyword access:keyword private_protected:modifier |:operator public:modifier")]
        public void A_verb_line(string line, string expected) => Assert.Equal(expected, Of(line));

        [Theory]
        [InlineData("where base=System.Exception modifier=static", "where:keyword base:property =:operator System:type .:operator Exception:type modifier:property =:operator static:modifier")]
        [InlineData("where not name_case=pascal_case", "where:keyword not:keyword name_case:property =:operator pascal_case:enumMember")]
        [InlineData("where is=class custom=IsLegacy", "where:keyword is:property =:operator class:type custom:property =:operator IsLegacy:method")]
        public void A_where_line(string line, string expected) => Assert.Equal(expected, Of("forbid reference method\n        " + line, 4));

        private static string Of(string body, int line = 3)
        {
            var text = $"namespace Contoso\n\nrule R1 \"T\"\n    {body}\n";
            var document = Document.Compile(NosfyLanguage.Create(NosfyHost.Editor), text);
            var lines = text.Split('\n');
            return string.Join(" ", Highlighting.Of(document)
                .Where(h => h.Line == line)
                .Select(h => $"{lines[h.Line].Substring(h.Character, h.Length)}:{h.Class.Type}"));
        }
    }
}
