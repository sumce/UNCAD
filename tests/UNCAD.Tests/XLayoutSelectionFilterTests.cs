using System.Linq;
using UNCAD.Core.Dwg;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>XLAYOUT 筛选表达式：空格/逗号等分隔、AND 语义、大小写不敏感。</summary>
    public sealed class XLayoutSelectionFilterTests
    {
        [Theory]
        [InlineData("MQBAN03", 1)]
        [InlineData("MQBAN03 电脑", 2)]
        [InlineData("a,b，c;d、e", 5)]
        [InlineData("  ", 0)]
        [InlineData(null, 0)]
        public void SplitTerms_SplitsOnCommonSeparators(string text, int expected)
            => Assert.Equal(expected, XLayoutSelectionFilter.SplitTerms(text).Count);

        [Theory]
        [InlineData("", true)]
        [InlineData("MQBAN03", true)]
        [InlineData("mqban03", true)]
        [InlineData("电脑", true)]
        [InlineData("MQBAN03 电脑", true)]
        [InlineData("MQBAN03 墙插", true)]   // OR：任一词命中即保留
        [InlineData("不存在", false)]
        public void MatchesCircuit_UsesOrSemanticsOnMachineAndCircuit(
            string filter, bool expected)
        {
            Assert.Equal(expected, XLayoutSelectionFilter.MatchesCircuit(
                "MQBAN03", "电脑插座1", filter));
        }

        [Fact]
        public void MatchesMachine_IgnoresCircuitNames()
        {
            Assert.True(XLayoutSelectionFilter.MatchesMachine("MQBAN03",
                XLayoutSelectionFilter.SplitTerms("MQBAN03")));
            Assert.False(XLayoutSelectionFilter.MatchesMachine("MQBAN03",
                XLayoutSelectionFilter.SplitTerms("电脑")));
        }

        [Fact]
        public void MatchesCircuit_EmptyTermsMatchEverything()
        {
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("M1", "A",
                XLayoutSelectionFilter.SplitTerms("")));
            Assert.True(XLayoutSelectionFilter.MatchesAny("anything", null));
        }

        [Fact]
        public void PastedMachineIdList_KeepsAnyListedMachine()
        {
            // 现场用法：把一串机台ID 粘进筛选框（空格或逗号分隔），只留下这些机台。
            string pasted = "MCWCE01 MDHCV02,MYDFI15，MYOMI02";
            var terms = XLayoutSelectionFilter.SplitTerms(pasted);
            Assert.Equal(4, terms.Count);
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "MYDFI15", "CPU 插座1", terms));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "MYOMI02", "PM", terms));
            Assert.False(XLayoutSelectionFilter.MatchesCircuit(
                "MQBAN03", "电脑插座1", terms));
            // 任一命中即可：列表里有一个不存在的词也不影响其它词的匹配。
            string withNoise = pasted + " I12 NOT-EXIST";
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("MYDFI15", "PM",
                XLayoutSelectionFilter.SplitTerms(withNoise)));
        }

        [Fact]
        public void Wildcard_SupportsPrefixSuffixMiddleAcrossFields()
        {
            string[] known = { "M651", "PSPM651" };
            // 回路字段以 PUMP 开头（旧实现去空格整串 StartsWith 会漏掉！）
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "M651", "PUMP1", "", XLayoutSelectionFilter.SplitTerms("PUMP*"),
                known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "M651", "电脑插座1", "", XLayoutSelectionFilter.SplitTerms("*插座*"),
                known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "PSPM651", "RCM", "", XLayoutSelectionFilter.SplitTerms("*651"),
                known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit(
                "M651", "RCM", "", XLayoutSelectionFilter.SplitTerms("M6?1"),
                known, XLayoutFilterMode.Smart));
        }

        [Fact]
        public void ExactExclusion_AndQuotedExact_DoNotFalseMatchTwins()
        {
            string[] known = { "M651", "PSPM651", "OHVC-M651" };
            var excl = XLayoutSelectionFilter.SplitTerms("!M651");
            Assert.False(XLayoutSelectionFilter.MatchesCircuit("M651", "RCM", "", excl, known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("PSPM651", "RCM", "", excl, known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("OHVC-M651", "RCM", "", excl, known, XLayoutFilterMode.Smart));

            var quoted = XLayoutSelectionFilter.SplitTerms("\"M651\"");
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("M651", "RCM", "", quoted, null, XLayoutFilterMode.Smart));
            Assert.False(XLayoutSelectionFilter.MatchesCircuit("PSPM651", "RCM", "", quoted, null, XLayoutFilterMode.Smart));
        }

        [Fact]
        public void SmartMode_CombinesMachineOr_QualifierAnd_AndExclusion()
        {
            string[] known = { "M651", "M623", "PSPM651" };
            var terms = XLayoutSelectionFilter.SplitTerms("M651 M623 电脑 !备用");
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("M651", "电脑插座1", "", terms, known, XLayoutFilterMode.Smart));
            Assert.True(XLayoutSelectionFilter.MatchesCircuit("M623", "电脑主站", "", terms, known, XLayoutFilterMode.Smart));
            Assert.False(XLayoutSelectionFilter.MatchesCircuit("M651", "水泵", "", terms, known, XLayoutFilterMode.Smart));
            Assert.False(XLayoutSelectionFilter.MatchesCircuit("M651", "备用电脑", "", terms, known, XLayoutFilterMode.Smart));
            Assert.False(XLayoutSelectionFilter.MatchesCircuit("PSPM651", "电脑", "", terms, known, XLayoutFilterMode.Smart));
        }

        [Theory]
        [InlineData("\"AC Rack 2-1\"")]
        [InlineData("“AC Rack 2-1”")]
        public void QuotedPhrasesCombineWithRangesExclusionsAndUpstream(string phrase)
        {
            var terms = XLayoutSelectionFilter.SplitTerms(
                "M01-M03，+" + phrase + " +\"DP 03\" !“备用，插座”");
            Assert.Equal(4, terms.Count);
            var matches = XLayoutSelectionFilter.PrepareCircuitFilter(terms,
                new[] { "M01", "M02", "M03" }, XLayoutFilterMode.Smart);
            Assert.True(matches("M02", "AC Rack 2-1", "DP 03"));
            Assert.False(matches("M02", "AC Rack 2-10", "DP 03"));
            Assert.False(matches("M04", "AC Rack 2-1", "DP 03"));
            Assert.False(matches("M02", "AC Rack 2-1", "DP 04"));
            var exclude = XLayoutSelectionFilter.PrepareCircuitFilter(
                XLayoutSelectionFilter.SplitTerms("！" + phrase), null, XLayoutFilterMode.Smart);
            Assert.False(exclude("M01", "AC Rack 2-1", ""));
            Assert.True(exclude("M01", "AC Rack 2-10", ""));
        }

        [Theory]
        [InlineData("603-612", "M1603", false)]
        [InlineData("603-612", "M1603/605", true)]
        [InlineData("603~612", "M1604/1603", false)]
        [InlineData("603-612", "M12345678901234603", false)]
        [InlineData("603-612", "M12345678901234603/612", true)]
        [InlineData("603-612", "M0605", true)]
        [InlineData("M603-M612", "M1603/605", false)]
        [InlineData("M603-M612", "M1603/M605", true)]
        [InlineData("M603-M612", "M6050", false)]
        [InlineData("M603-M612", "M0605", true)]
        [InlineData("603", "M1603", true)]
        [InlineData("!603-612", "M1603", true)]
        [InlineData("!603-612", "M1603/605", false)]
        public void RangesEvaluateCompleteDigitRunsAndKeepLookingPastSeparators(
            string query, string machine, bool expected)
        {
            var terms = XLayoutSelectionFilter.SplitTerms(query);
            Assert.Equal(expected, XLayoutSelectionFilter.MatchesMachine(machine, terms));
            var matches = XLayoutSelectionFilter.PrepareCircuitFilter(terms,
                new[] { machine }, XLayoutFilterMode.Smart);
            Assert.Equal(expected, matches(machine, "照明", "DP-01"));
        }

        [Theory]
        [InlineData("C00*", 99)]
        [InlineData("M0* +C0 !M002", 979)]
        [InlineData("C0001", 1)]
        [InlineData("M001", 20)]
        [InlineData("", 1000)]
        [InlineData("UP000?", 9)]
        [InlineData("*?*", 0)]
        public void PreparedFilter_PreservesThousandFrameHitSets(string query, int count)
        {
            string[] known = Enumerable.Range(1, 50).Select(i => "M" + i.ToString("000")).ToArray();
            var matches = XLayoutSelectionFilter.PrepareCircuitFilter(
                XLayoutSelectionFilter.SplitTerms(query), known, XLayoutFilterMode.Smart);
            int hits = 0;
            for (int i = 1; i <= 1000; i++)
            {
                string machine = known[(i - 1) % known.Length];
                string suffix = i.ToString("0000");
                bool hit = matches(machine, "C" + suffix, "UP" + suffix);
                bool expected = query == "C00*" ? i <= 99
                    : query == "M0* +C0 !M002" ? i < 1000 && machine != "M002"
                    : query == "C0001" ? i == 1
                    : query == "M001" ? machine == "M001"
                    : query == "UP000?" ? i <= 9 : query == "";
                Assert.Equal(expected, hit);
                if (hit) hits++;
            }
            Assert.Equal(count, hits);
        }

        [Theory]
        [InlineData("A*B?C*", "aBBxxB5C6", true)]
        [InlineData("A*B?C*", "aBBxxB56C", false)]
        [InlineData("A**B*", "A B C", true)]
        [InlineData("A*B*", "XB", false)]
        [InlineData("A.*", "A123", false)]
        [InlineData("A.*", "A.1", true)]
        public void WildcardsUseWholeFieldsAndTreatOtherSymbolsLiterally(
            string pattern, string value, bool expected)
            => Assert.Equal(expected, XLayoutSelectionFilter.MatchesAny(value,
                XLayoutSelectionFilter.SplitTerms(pattern)));
    }
}
