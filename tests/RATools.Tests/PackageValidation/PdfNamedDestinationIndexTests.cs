using RATools.Application.PackageValidation;
using RATools.Infrastructure.PackageValidation;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RATools.Tests.PackageValidation;

public sealed class PdfNamedDestinationIndexTests
{
    [Theory]
    [InlineData("8 0 obj\n/Fit\nendobj\n", "Fit", true)]
    [InlineData("8 0 obj\n/Fi#74\nendobj\n", "Fit", true)]
    [InlineData("8 0 obj\n/#46#69#74#42 %mode\nendobj%end", "FitB", true)]
    [InlineData("8 0 obj\n/Fi#74BH\nendobj\n", "FitBH", true)]
    [InlineData("8 0 obj\n/Fit\nendobj", "Fit", false)]
    [InlineData("8 0 obj\n/Fit\nendobjX\n", "Fit", false)]
    [InlineData("8 0 obj\n/Fit null endobj\n", "Fit", false)]
    [InlineData("8 0 obj\n/FitB\nendobj\n", "Fit", false)]
    [InlineData("8 0 obj\n(Fit)\nendobj\n", "Fit", false)]
    [InlineData("8 0 obj\n/Fi#7\nendobj\n", "Fit", false)]
    [InlineData("8 0 obj\n/Fi#GG\nendobj\n", "Fit", false)]
    [InlineData("8 0 obj\n/Fi#00t\nendobj\n", "Fit", false)]
    [InlineData("8 1 obj\n/Fit\nendobj\n", "Fit", false)]
    [InlineData("9 0 obj\n/Fit\nendobj\n", "Fit", false)]
    public void ViewModeNameRequiresCompleteOriginalBytes(string raw, string mode, bool expected)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        var name = NameToken.Create(mode);
        var source = new ObjectToken(XrefLocation.File(0), new(8, 0), name);
        stream.Position = 2;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckNameObject(new(8, 0), source, name));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [InlineData("source-id")]
    [InlineData("source-data")]
    [InlineData("offset")]
    [InlineData("bytes")]
    [InlineData("window")]
    [InlineData("cancel")]
    [InlineData("changed")]
    public void ViewModeNameKeepsOriginalIdentityBudgetsAndPosition(string scenario)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes("8 0 obj\n" + (scenario == "window" ? new string(' ', 4096) : "") + "/Fit\nendobj\n"));
        using var cancellation = new CancellationTokenSource();
        var name = NameToken.Create("Fit");
        var source = new ObjectToken(XrefLocation.File(scenario == "offset" ? 1 : 0), new(scenario == "source-id" ? 9 : 8, 0),
            scenario == "source-data" ? NullToken.Instance : name);
        var original = new PdfPigNullActivationReader(stream, scenario == "bytes" ? new() { MaxFileBytes = 10 } : new(), () =>
        {
            if (scenario == "cancel") { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); }
            if (scenario == "changed") throw new PackageInputChangedException("view-mode-original");
        }, cancellation.Token);
        stream.Position = 2;
        if (scenario == "cancel") Assert.ThrowsAny<OperationCanceledException>(() => original.CheckNameObject(new(8, 0), source, name));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => original.CheckNameObject(new(8, 0), source, name));
        else Assert.False(original.CheckNameObject(new(8, 0), source, name));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [MemberData(nameof(NamedViewCases))]
    public void IndirectViewModeAllWrappersKeepExactPageEvidence(string view, int wrapper, bool byteString)
    {
        var space = view.IndexOf(' ');
        var mode = space < 0 ? view : view[..space];
        var directParameters = space < 0 ? "" : view[(space + 1)..];
        var modeObject = (byteString ? 9 : 8) + (wrapper is 0 or 4 ? 0 : wrapper == 3 ? 2 : 1);
        foreach (var indirectParameters in new[] { false, true })
            foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
            {
                var parameters = directParameters.Length == 0 ? [] : directParameters.Split(' ');
                var objects = new List<string> { "/" + mode[0] + "#" + ((int)mode[1]).ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + mode[2..] };
                var parameterText = directParameters;
                if (indirectParameters)
                {
                    parameterText = string.Join(' ', parameters.Select((_, i) => (modeObject + i + 1) + " 0 R"));
                    objects.AddRange(parameters);
                }
                var index = Inspect(BuildNamedView("[" + page + " " + modeObject + " 0 R " + parameterText + "]", wrapper, byteString, objects.ToArray()));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
                if (page == "3 0 R") Assert.Empty(missing);
                else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
            }
    }

    [Theory]
    [InlineData("9 0 R", "", "/Unknown")]
    [InlineData("9 0 R", "", "(Fit)")]
    [InlineData("9 0 R", "", "null")]
    [InlineData("9 0 R", "", "100")]
    [InlineData("9 0 R", "", "10 0 R")]
    [InlineData("9 0 R", "", "9 0 R")]
    [InlineData("9 1 R", "", "/Fit")]
    [InlineData("99 0 R", "", "/Fit")]
    [InlineData("9 0 R", "null", "/Fit")]
    [InlineData("9 0 R", "", "/FitH")]
    [InlineData("9 0 R", "null null -1", "/XYZ")]
    [InlineData("9 0 R", "0 0 0 100", "/FitR")]
    public void IndirectViewModeInvalidObjectsAndGrammarStayUnknown(string reference, string parameters, string value)
    {
        using var stream = new MemoryStream(BuildNamedView("[99 0 R " + reference + " " + parameters + "]", 0, true, value, "/Fit"));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        if (reference is "9 1 R" or "99 0 R")
        {
            // PdfPig rejects these malformed name-tree targets before the
            // supplementary reader. Its own lookup checks are covered below.
            Assert.NotNull(facts.Basics.ParseError);
            Assert.Null(facts.NamedDestinationIndex);
            return;
        }
        Assert.Null(facts.Basics.ParseError);
        var index = Assert.IsType<PdfNamedDestinationIndex>(facts.NamedDestinationIndex);
        Assert.True(index.ByteStringsComplete);
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Theory]
    [InlineData("missing-qualifier")]
    [InlineData("qualification-false")]
    [InlineData("wrong-number")]
    [InlineData("wrong-generation")]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("wrong-length")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("read-changed")]
    [InlineData("qualification-changed")]
    [InlineData("read-io")]
    [InlineData("qualification-limit")]
    public void ViewModeCallbacksPreserveInventoryAndNeverReadParametersBeforeQualification(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B [99 0 R 8 0 R 9 0 R] >>", "/FitH", "100"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reads = 0; var qualifications = 0; var parameterReads = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber == 9) parameterReads++;
            if (reference.ObjectNumber != 8) return source;
            reads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "read-changed") throw new PackageInputChangedException("mode-read");
            if (scenario == "read-io") throw new IOException("mode-read");
            if (scenario == "missing") return null;
            if (scenario is "unknown" or "wrong-length") return new ObjectToken(source.Position, reference, NameToken.Create(scenario == "unknown" ? "Other" : "Fit"));
            return scenario is "wrong-number" or "wrong-generation" ? new ObjectToken(source.Position,
                new(scenario == "wrong-number" ? 88 : 8, scenario == "wrong-generation" ? 1 : 0), source.Data) : source;
        }, (_, _) => true, new(), cancellation.Token, _ => false, qualifyViewParameter: (_, _) => true,
            qualifyViewMode: scenario == "missing-qualifier" ? null : (_, _) =>
            {
                qualifications++;
                if (scenario == "qualification-cancel") cancellation.Cancel();
                if (scenario == "qualification-changed") throw new PackageInputChangedException("mode-qualification");
                if (scenario == "qualification-limit") throw new PdfInspectionLimitException("mode-budget");
                return false;
            });
        if (scenario.EndsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario.EndsWith("changed", StringComparison.Ordinal)) Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "read-io" or "qualification-limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario == "missing-qualifier" ? 0 : 1, reads);
        Assert.Equal(scenario.StartsWith("qualification-", StringComparison.Ordinal) ? 1 : 0, qualifications);
        Assert.Equal(0, parameterReads);
    }

    [Fact]
    public void ViewModeResolutionKeepsOriginalArrayAndWorkBoundary()
    {
        using var stream = new MemoryStream(BuildNamedView("[99 0 R 8 0 R 9 0 R]", 0, false, "/FitH", "100"));
        using var document = PdfDocument.Open(stream);
        var dictionary = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(7, 0)).Data);
        var originalArray = Assert.IsType<ArrayToken>(dictionary.Data["Missing"]);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false,
            qualifyViewMode: (_, _) => true, qualifyViewParameter: (_, _) => true)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        Assert.True(Read(sufficient - 1).NamesComplete);
        Assert.Empty(Read(sufficient - 1).MissingPageNames);
        Assert.IsType<IndirectReferenceToken>(originalArray.Data[1]);
        Assert.IsType<IndirectReferenceToken>(originalArray.Data[2]);
    }

    [Theory]
    [InlineData("Fit", "", false)]
    [InlineData("Fit", "", true)]
    [InlineData("FitB", "", false)]
    [InlineData("FitB", "", true)]
    [InlineData("FitH", "null", false)]
    [InlineData("FitH", "null", true)]
    [InlineData("FitV", "-10", false)]
    [InlineData("FitV", "-10", true)]
    [InlineData("FitBH", "10", false)]
    [InlineData("FitBH", "10", true)]
    [InlineData("FitBV", "null", false)]
    [InlineData("FitBV", "null", true)]
    [InlineData("FitR", "0 0 100 100", false)]
    [InlineData("FitR", "0 0 100 100", true)]
    [InlineData("XYZ", "null null 0", false)]
    [InlineData("XYZ", "null null 0", true)]
    public void NamedIndirectViewModeRetainsMissingPage(string mode, string parameters, bool byteString)
    {
        var modeObject = byteString ? 9 : 8;
        var array = "[99 0 R " + modeObject + " 0 R " + parameters + "]";
        var index = Inspect(byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>", "/" + mode)
            : Build("/Dests 7 0 R", "<< /Missing " + array + " >>", "/" + mode));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData("8 0 obj\n100\nendobj\n", 100, true)]
    [InlineData("8 0 obj\n+100.0\nendobj\n", 100, true)]
    [InlineData("8 0 obj\n-.5 %number\nendobj%end", -0.5, true)]
    [InlineData("8 0 obj\n.5\nendobj\n", 0.5, true)]
    [InlineData("8 0 obj\n1.\nendobj\n", 1, true)]
    [InlineData("8 0 obj\n-0\nendobj\n", 0, true)]
    [InlineData("8 0 obj\n100\nendobj", 100, false)]
    [InlineData("8 0 obj\n100\nendobjX\n", 100, false)]
    [InlineData("8 0 obj\n100 null endobj\n", 100, false)]
    [InlineData("8 0 obj\n99\nendobj\n", 100, false)]
    [InlineData("8 1 obj\n100\nendobj\n", 100, false)]
    [InlineData("9 0 obj\n100\nendobj\n", 100, false)]
    [InlineData("8 0 obj\n1e2\nendobj\n", 100, false)]
    [InlineData("8 0 obj\n100x\nendobj\n", 100, false)]
    public void ViewParameterNumberRequiresCompleteOriginalBytes(string raw, double value, bool expected)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        var number = new NumericToken(value);
        stream.Position = 1;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckNumberObject(new(8, 0), new(XrefLocation.File(0), new(8, 0), number), number));
        Assert.Equal(1, stream.Position);
    }

    [Theory]
    [InlineData("source-id")]
    [InlineData("source-data")]
    [InlineData("offset")]
    [InlineData("bytes")]
    [InlineData("window")]
    [InlineData("nan")]
    [InlineData("cancel")]
    [InlineData("changed")]
    public void ViewParameterNumberKeepsOriginalIdentityBudgetsAndPosition(string scenario)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes("8 0 obj\n" + (scenario == "window" ? new string(' ', 4096) : "") + "100\nendobj\n"));
        using var cancellation = new CancellationTokenSource();
        var number = new NumericToken(scenario == "nan" ? double.NaN : 100);
        var source = new ObjectToken(XrefLocation.File(scenario == "offset" ? 1 : 0), new(scenario == "source-id" ? 9 : 8, 0),
            scenario == "source-data" ? NullToken.Instance : number);
        var original = new PdfPigNullActivationReader(stream, scenario == "bytes" ? new() { MaxFileBytes = 10 } : new(), () =>
        {
            if (scenario == "cancel") { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); }
            if (scenario == "changed") throw new PackageInputChangedException("view-parameter-original");
        }, cancellation.Token);
        stream.Position = 2;
        if (scenario == "cancel") Assert.ThrowsAny<OperationCanceledException>(() => original.CheckNumberObject(new(8, 0), source, number));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => original.CheckNumberObject(new(8, 0), source, number));
        else Assert.False(original.CheckNumberObject(new(8, 0), source, number));
        Assert.Equal(2, stream.Position);
    }

    public static IEnumerable<object[]> IndirectViewParameterCases()
    {
        string[] modes = ["FitH", "FitV", "FitBH", "FitBV", "FitR", "XYZ"];
        foreach (var mode in modes)
            for (var wrapper = 0; wrapper < 6; wrapper++)
                foreach (var byteString in new[] { false, true }) yield return [mode, wrapper, byteString];
    }

    [Theory]
    [MemberData(nameof(IndirectViewParameterCases))]
    public void IndirectViewParameterAllWrappersKeepQualifiedPageEvidence(string mode, int wrapper, bool byteString)
    {
        foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
        {
            var firstParameter = (byteString ? 9 : 8) + (wrapper is 0 or 4 ? 0 : wrapper == 3 ? 2 : 1);
            string[] parameters = mode switch { "FitR" => ["-10.5", "-20", "100", "200.5"], "XYZ" => ["null", "10.5", "0"], _ => ["null"] };
            var references = string.Join(' ', parameters.Select((_, i) => (firstParameter + i) + " 0 R"));
            var index = Inspect(BuildNamedView("[" + page + " /" + mode + " " + references + "]", wrapper, byteString, parameters));
            Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
            var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
            if (page == "3 0 R") Assert.Empty(missing);
            else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
        }
    }

    [Theory]
    [InlineData("FitH 9 0 R", "false")]
    [InlineData("FitV 9 0 R", "(10)")]
    [InlineData("FitBH 9 0 R", "/Fit")]
    [InlineData("FitBV 9 0 R", "[]")]
    [InlineData("FitH 9 0 R", "10 0 R")]
    [InlineData("FitH 9 0 R", "9 0 R")]
    [InlineData("FitH 9 1 R", "100")]
    [InlineData("FitH 99 0 R", "100")]
    [InlineData("FitR 0 0 9 0 R 100", "null")]
    [InlineData("FitR 0 0 9 0 R 100", "-1")]
    [InlineData("FitR 0 0 9 0 R 100", "0")]
    [InlineData("XYZ null null 9 0 R", "-1")]
    [InlineData("XYZ null null 9 0 R", "false")]
    public void IndirectViewParameterInvalidResolvedValuesStayUnknown(string view, string value)
    {
        var index = Inspect(BuildNamedView("[99 0 R /" + view + "]", 0, true, value, "100"));
        Assert.True(index.ByteStringsComplete);
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Fact]
    public void IndirectViewModeAndParameterObjectWindowRemainUnqualified()
    {
        var mode = Inspect(BuildNamedView("[99 0 R 9 0 R 100]", 0, true, "/Unknown"));
        Assert.True(mode.ByteStringsComplete); Assert.Empty(mode.MissingPageByteStrings);
        var window = Inspect(BuildNamedView("[99 0 R /FitH 9 0 R]", 0, true, new string(' ', 4096) + "100"));
        Assert.True(window.ByteStringsComplete); Assert.Empty(window.MissingPageByteStrings);
    }

    [Theory]
    [InlineData("qualification-false")]
    [InlineData("missing-qualifier")]
    [InlineData("wrong-number")]
    [InlineData("wrong-generation")]
    [InlineData("missing")]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("read-changed")]
    [InlineData("qualification-changed")]
    [InlineData("read-io")]
    [InlineData("qualification-limit")]
    public void ViewParameterCallbacksPreserveInventoryAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B [99 0 R /FitH 8 0 R] >>", "100"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reads = 0; var qualifications = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 8) return source;
            reads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "read-changed") throw new PackageInputChangedException("parameter-read");
            if (scenario == "read-io") throw new IOException("parameter-read");
            if (scenario == "missing") return null;
            if (scenario is "nan" or "infinity") return new ObjectToken(source.Position, reference, new NumericToken(scenario == "nan" ? double.NaN : double.PositiveInfinity));
            return scenario is "wrong-number" or "wrong-generation" ? new ObjectToken(source.Position,
                new(scenario == "wrong-number" ? 88 : 8, scenario == "wrong-generation" ? 1 : 0), source.Data) : source;
        }, (_, _) => true, new(), cancellation.Token, _ => false, qualifyViewParameter: scenario == "missing-qualifier" ? null : (_, _) =>
        {
            qualifications++;
            if (scenario == "qualification-cancel") cancellation.Cancel();
            if (scenario == "qualification-changed") throw new PackageInputChangedException("parameter-qualification");
            if (scenario == "qualification-limit") throw new PdfInspectionLimitException("parameter-qualification");
            return scenario != "qualification-false";
        });
        if (scenario.EndsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario.EndsWith("changed", StringComparison.Ordinal)) Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "read-io" or "qualification-limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario == "missing-qualifier" ? 0 : 1, reads);
        Assert.Equal(scenario.StartsWith("qualification-", StringComparison.Ordinal) ? 1 : 0, qualifications);
    }

    [Fact]
    public void ViewParameterResolutionDoesNotMutateParserArrayAndConsumesBudget()
    {
        using var stream = new MemoryStream(BuildNamedView("[99 0 R /XYZ 8 0 R 8 0 R 8 0 R]", 0, false, "100"));
        using var document = PdfDocument.Open(stream);
        var dictionary = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(7, 0)).Data);
        var originalArray = Assert.IsType<ArrayToken>(dictionary.Data["Missing"]);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false, qualifyViewParameter: (_, _) => true)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete); Assert.Empty(limited.MissingPageNames);
        for (var i = 2; i < 5; i++) Assert.IsType<IndirectReferenceToken>(originalArray.Data[i]);
    }

    [Theory]
    [InlineData("FitH", false)]
    [InlineData("FitH", true)]
    [InlineData("FitV", false)]
    [InlineData("FitV", true)]
    [InlineData("FitBH", false)]
    [InlineData("FitBH", true)]
    [InlineData("FitBV", false)]
    [InlineData("FitBV", true)]
    [InlineData("FitR", false)]
    [InlineData("FitR", true)]
    [InlineData("XYZ", false)]
    [InlineData("XYZ", true)]
    public void NamedIndirectViewParameterRetainsMissingPage(string mode, bool byteString)
    {
        var parameter = byteString ? 9 : 8;
        var view = mode switch { "FitR" => "FitR 0 0 " + parameter + " 0 R 100", "XYZ" => "XYZ null null " + parameter + " 0 R", _ => mode + " " + parameter + " 0 R" };
        var array = "[99 0 R /" + view + "]";
        var index = Inspect(byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>", "100")
            : Build("/Dests 7 0 R", "<< /Missing " + array + " >>", "100"));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    public static IEnumerable<object[]> SNullDestinationCases()
    {
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
                foreach (var indirectD in new[] { false, true })
                    foreach (var indirectS in new[] { false, true }) yield return [inline, byteString, indirectD, indirectS];
    }

    [Theory]
    [MemberData(nameof(SNullDestinationCases))]
    public void NamedSNullAllFormsKeepExactPageEvidence(bool inline, bool byteString, bool indirectD, bool indirectS)
    {
        var firstObject = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var nullNumber = firstObject + (indirectD ? 1 : 0);
        foreach (var optionals in new[] { "", "/Type null /Next null", "/Type " + nullNumber + " 0 R /Next " + nullNumber + " 0 R" })
            foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
            {
                var array = "[" + page + " /XYZ null null 0]";
                var dictionary = "<< /#53 " + (indirectS ? nullNumber + " 0 R" : "null") +
                    " /D " + (indirectD ? firstObject + " 0 R" : array) + " " + optionals + " >>";
                var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, indirectD ? [array, "null"] : ["null"]));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
                if (page == "3 0 R") Assert.Empty(missing);
                else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
            }
    }

    [Theory]
    [InlineData("/S null /Type /Action")]
    [InlineData("/S 11 0 R /Type /Action")]
    [InlineData("/S null /S null")]
    [InlineData("/S /URI /S null")]
    [InlineData("/S null /#53 null")]
    [InlineData("/S 11 0 R /S null")]
    [InlineData("/S 11 1 R")]
    [InlineData("/S 99 0 R")]
    [InlineData("/S false")]
    [InlineData("/S (null)")]
    [InlineData("/S null /Next []")]
    [InlineData("/S null /Custom null")]
    public void NamedSNullInconsistentIdentityAndOriginalKeysStayUnknown(string fields)
    {
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
            {
                var index = Inspect(BuildGoToDictionary("<< /D [99 0 R /Fit] " + fields + " >>", inline, byteString, "null", "null", "null", "null"));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                Assert.Empty(byteString ? index.MissingPageByteStrings : index.MissingPageNames);
            }
    }

    [Theory]
    [InlineData("/GoTo")]
    [InlineData("/Action")]
    [InlineData("false")]
    [InlineData("[]")]
    [InlineData("10 0 R")]
    [InlineData("9 0 R")]
    public void NamedSNullDoesNotTreatIndirectActionNameOrChainAsOmission(string value)
    {
        var index = Inspect(BuildGoToDictionary("<< /D [99 0 R /Fit] /S 9 0 R >>", true, true, value, "null"));
        Assert.True(index.ByteStringsComplete);
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamedSNullUsesExactOriginalLocation(bool duplicateFirst)
    {
        const string valid = "<< /D [99 0 R /Fit] /S null >>";
        const string duplicate = "<< /D [99 0 R /Fit] /S null /#53 null >>";
        var first = duplicateFirst ? duplicate : valid;
        var second = duplicateFirst ? valid : duplicate;
        var names = Inspect(Build("/Dests 7 0 R", "<< /A " + first + " /B " + second + " >>"));
        Assert.True(names.NamesComplete);
        Assert.Equal(duplicateFirst ? "B" : "A", Assert.Single(names.MissingPageNames));
        var strings = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(A) " + first + " (B) " + second + "] >>"));
        Assert.True(strings.ByteStringsComplete);
        Assert.Equal(duplicateFirst ? "42" : "41", Assert.Single(strings.MissingPageByteStrings));
    }

    [Fact]
    public void NamedSNullIndirectQualificationConsumesWork()
    {
        using var stream = new MemoryStream(BuildGoToDictionary("<< /D [99 0 R /Fit] /S 9 0 R >>", false, false, "null"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false, qualifyNullObject: _ => true)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void NamedSNullRetainsMissingPage(bool inline, bool byteString, bool indirectS)
    {
        var number = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var dictionary = "<< /D [99 0 R /Fit] /S " + (indirectS ? number + " 0 R" : "null") + " >>";
        var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, indirectS ? ["null"] : []));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData("8 0 obj\nnull\nendobj\n", true)]
    [InlineData("8 0 obj\n%comment\nnull %value\nendobj%end", true)]
    [InlineData("8 0 obj\nnull\nendobj", false)]
    [InlineData("8 0 obj\nnull\nendobjX\n", false)]
    [InlineData("8 0 obj\nnull false endobj\n", false)]
    [InlineData("8 0 obj\nfalse\nendobj\n", false)]
    [InlineData("8 0 obj\n9 0 R\nendobj\n", false)]
    [InlineData("8 0 obj\nnullx\nendobj\n", false)]
    [InlineData("8 1 obj\nnull\nendobj\n", false)]
    [InlineData("9 0 obj\nnull\nendobj\n", false)]
    [InlineData(" 8 0 obj\nnull\nendobj\n", false)]
    public void OptionalNullOriginalObjectRequiresExactCompleteBytes(string raw, bool expected)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        stream.Position = 2;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckNullObject(new(8, 0), new(XrefLocation.File(0), new(8, 0), NullToken.Instance)));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("offset")]
    [InlineData("not-null")]
    [InlineData("bytes")]
    [InlineData("cancel")]
    [InlineData("changed")]
    public void OptionalNullOriginalObjectPreservesIdentityBudgetAndPosition(string scenario)
    {
        using var stream = new MemoryStream("8 0 obj\nnull\nendobj\n"u8.ToArray());
        using var cancellation = new CancellationTokenSource();
        var source = new ObjectToken(XrefLocation.File(scenario == "offset" ? 1 : 0), new(scenario == "wrong-id" ? 9 : 8, 0),
            scenario == "not-null" ? new NumericToken(0) : NullToken.Instance);
        var limits = scenario == "bytes" ? new PackageReadLimits { MaxFileBytes = 10 } : new();
        var original = new PdfPigNullActivationReader(stream, limits, () =>
        {
            if (scenario == "cancel") { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); }
            if (scenario == "changed") throw new PackageInputChangedException("original-null-changed");
        }, cancellation.Token);
        stream.Position = 2;
        if (scenario == "cancel") Assert.ThrowsAny<OperationCanceledException>(() => original.CheckNullObject(new(8, 0), source));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => original.CheckNullObject(new(8, 0), source));
        else Assert.False(original.CheckNullObject(new(8, 0), source));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [MemberData(nameof(NullOptionalDestinationCases))]
    public void OptionalIndirectNullAllFormsKeepPageEvidence(bool inline, bool byteString, bool indirectD, bool action)
    {
        var firstObject = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var nullNumber = firstObject + (indirectD ? 1 : 0);
        string[] fields = ["/Type " + nullNumber + " 0 R", "/Next " + nullNumber + " 0 R",
            "/Ty#70e " + nullNumber + " 0 R /Ne#78t " + nullNumber + " 0 R"];
        foreach (var field in fields)
            foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
            {
                var array = "[" + page + " /XYZ null null 0]";
                var dictionary = "<< /D " + (indirectD ? firstObject + " 0 R" : array) + " " + field + (action ? " /S /GoTo" : "") + " >>";
                var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, indirectD ? [array, "null"] : ["null"]));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
                if (page == "3 0 R") Assert.Empty(missing);
                else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
            }
    }

    [Theory]
    [InlineData("false")]
    [InlineData("/Action")]
    [InlineData("[]")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("10 0 R")]
    [InlineData("9 0 R")]
    public void OptionalIndirectNullDoesNotFollowChainsOrTreatOtherObjectsAsNull(string value)
    {
        foreach (var field in new[] { "Type", "Next" })
        {
            var index = Inspect(BuildGoToDictionary("<< /S /GoTo /D [99 0 R /Fit] /" + field + " 9 0 R >>", true, true, value, "null"));
            Assert.True(index.ByteStringsComplete);
            Assert.Empty(index.MissingPageByteStrings);
        }
    }

    [Theory]
    [InlineData("8 0 R")]
    [InlineData("9 1 R")]
    [InlineData("99 0 R")]
    public void OptionalIndirectNullMissingWrongGenerationAndOwnerReferencesStayUnknown(string reference)
    {
        var index = Inspect(BuildGoToDictionary("<< /D [99 0 R /Fit] /Type " + reference + " >>", false, false, "null"));
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("/Type 9 0 R /Type 9 0 R")]
    [InlineData("/Type /Other /Ty#70e 9 0 R")]
    [InlineData("/Next << /S /GoTo /D [3 0 R /Fit] >> /Next 9 0 R")]
    [InlineData("/Next 9 0 R /Ne#78t 9 0 R")]
    [InlineData("/S 9 1 R")]
    [InlineData("/Custom 9 0 R")]
    public void OptionalIndirectNullDoesNotHideDuplicateOrUnsupportedFields(string fields)
    {
        var index = Inspect(BuildGoToDictionary("<< /D [99 0 R /Fit] " + fields + " >>", true, true, "null"));
        Assert.True(index.ByteStringsComplete);
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Theory]
    [InlineData("dictionary-false")]
    [InlineData("no-null-qualifier")]
    [InlineData("wrong-number")]
    [InlineData("wrong-generation")]
    [InlineData("missing")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("qualification-false")]
    public void NamedSNullCallbacksPreserveKeysAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B 8 0 R >>",
            "<< /D [99 0 R /Fit] /S 9 0 R >>", "null"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reads = 0; var qualifications = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 9) return source;
            reads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "changed") throw new PackageInputChangedException("null-object-changed");
            if (scenario == "io") throw new IOException("null-object-unavailable");
            if (scenario == "missing") return null;
            return scenario is "wrong-number" or "wrong-generation"
                ? new ObjectToken(source.Position, new(scenario == "wrong-number" ? 99 : 9, scenario == "wrong-generation" ? 1 : 0), source.Data) : source;
        }, (reference, _) => reference.ObjectNumber != 8 || scenario != "dictionary-false", new(), cancellation.Token, _ => false,
            qualifyNullObject: scenario == "no-null-qualifier" ? null : _ =>
            {
                qualifications++;
                if (scenario == "qualification-cancel") cancellation.Cancel();
                if (scenario == "limit") throw new PdfInspectionLimitException("null-object-budget");
                return scenario != "qualification-false";
            });
        if (scenario.EndsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "io" or "limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario is "dictionary-false" or "no-null-qualifier" ? 0 : 1, reads);
        Assert.Equal(scenario is "qualification-cancel" or "limit" or "qualification-false" ? 1 : 0, qualifications);
    }

    [Theory]
    [InlineData("dictionary-false")]
    [InlineData("no-null-qualifier")]
    [InlineData("wrong-number")]
    [InlineData("wrong-generation")]
    [InlineData("missing")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("qualification-false")]
    public void OptionalIndirectNullCallbacksPreserveKeysAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B 8 0 R >>",
            "<< /D [99 0 R /Fit] /Type 9 0 R >>", "null"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reads = 0; var qualifications = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 9) return source;
            reads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "changed") throw new PackageInputChangedException("null-object-changed");
            if (scenario == "io") throw new IOException("null-object-unavailable");
            if (scenario == "missing") return null;
            return scenario is "wrong-number" or "wrong-generation"
                ? new ObjectToken(source.Position, new(scenario == "wrong-number" ? 99 : 9, scenario == "wrong-generation" ? 1 : 0), source.Data) : source;
        }, (reference, _) => reference.ObjectNumber != 8 || scenario != "dictionary-false", new(), cancellation.Token, _ => false,
            qualifyNullObject: scenario == "no-null-qualifier" ? null : _ =>
            {
                qualifications++;
                if (scenario == "qualification-cancel") cancellation.Cancel();
                if (scenario == "limit") throw new PdfInspectionLimitException("null-object-budget");
                return scenario != "qualification-false";
            });
        if (scenario.EndsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "io" or "limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario is "dictionary-false" or "no-null-qualifier" ? 0 : 1, reads);
        Assert.Equal(scenario is "qualification-cancel" or "limit" or "qualification-false" ? 1 : 0, qualifications);
    }

    [Fact]
    public void OptionalIndirectNullRequiresOriginalWindowAndWorkBudget()
    {
        var index = Inspect(BuildGoToDictionary("<< /D [99 0 R /Fit] /Type 9 0 R >>", true, true, new string(' ', 4096) + "null"));
        Assert.True(index.ByteStringsComplete); Assert.Empty(index.MissingPageByteStrings);
        using var stream = new MemoryStream(BuildGoToDictionary("<< /D [99 0 R /Fit] /Type 9 0 R >>", false, false, "null"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false, qualifyNullObject: _ => true)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        Assert.True(Read(sufficient - 1).NamesComplete);
        Assert.Empty(Read(sufficient - 1).MissingPageNames);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void NamedOptionalIndirectNullRetainsMissingPage(bool inline, bool byteString, bool action)
    {
        var number = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var dictionary = "<< /D [99 0 R /Fit] /Type " + number + " 0 R /Next " + number + " 0 R " + (action ? "/S /GoTo" : "") + " >>";
        var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, "null"));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    public static IEnumerable<object[]> NullOptionalDestinationCases()
    {
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
                foreach (var indirectD in new[] { false, true })
                    foreach (var action in new[] { false, true }) yield return [inline, byteString, indirectD, action];
    }

    [Theory]
    [MemberData(nameof(NullOptionalDestinationCases))]
    public void NamedNullOptionalAllFormsRetainExactPageEvidence(bool inline, bool byteString, bool indirectD, bool action)
    {
        string[] optional = action
            ? ["/Type null", "/Next null", "/Ty#70e null /Ne#78t null", "/Type /Action /Next null"]
            : ["/Type null", "/Next null", "/Ty#70e null /Ne#78t null"];
        foreach (var entries in optional)
            foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
            {
                var array = "[" + page + " /XYZ null null 0]";
                var number = (byteString ? 9 : 8) + (inline ? 0 : 1);
                var destination = indirectD ? number + " 0 R" : array;
                var dictionary = "<< " + entries + " /D " + destination + (action ? " /S /GoTo" : "") + " >>";
                var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, indirectD ? [array] : []));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
                if (page == "3 0 R") Assert.Empty(missing);
                else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
            }
    }

    [Theory]
    [InlineData("/Type null /Type null")]
    [InlineData("/Type /Other /Type null")]
    [InlineData("/Type null /Ty#70e null")]
    [InlineData("/Next null /Next null")]
    [InlineData("/Next << /S /GoTo /D [3 0 R /Fit] >> /Next null")]
    [InlineData("/Next null /Ne#78t null")]
    [InlineData("/Type 11 1 R")]
    [InlineData("/Next 11 1 R")]
    [InlineData("/Type false")]
    [InlineData("/Next false")]
    [InlineData("/Next []")]
    [InlineData("/Next << /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("/S false /Type null /Next null")]
    [InlineData("/S /GoToR /Type null")]
    [InlineData("/Custom null")]
    [InlineData("/F null")]
    [InlineData("/Type /Action")]
    [InlineData("/D null /Next null")]
    public void NamedNullOptionalUnqualifiedFieldsNeverAuthorizeMissingPage(string entries)
    {
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
            {
                var dictionary = "<< /D [99 0 R /Fit] " + entries + " >>";
                var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, "null", "null", "null", "null"));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                Assert.Empty(byteString ? index.MissingPageByteStrings : index.MissingPageNames);
            }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamedNullOptionalSameValueCannotBorrowAnotherRawLocation(bool duplicateFirst)
    {
        const string valid = "<< /S /GoTo /D [99 0 R /Fit] /Type null /Next null >>";
        const string duplicate = "<< /S /GoTo /D [99 0 R /Fit] /Type null /Type null /Next null >>";
        var first = duplicateFirst ? duplicate : valid;
        var second = duplicateFirst ? valid : duplicate;
        var names = Inspect(Build("/Dests 7 0 R", "<< /A " + first + " /B " + second + " >>"));
        Assert.True(names.NamesComplete);
        Assert.Equal(duplicateFirst ? "B" : "A", Assert.Single(names.MissingPageNames));
        var strings = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(A) " + first + " (B) " + second + "] >>"));
        Assert.True(strings.ByteStringsComplete);
        Assert.Equal(duplicateFirst ? "42" : "41", Assert.Single(strings.MissingPageByteStrings));
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("8 0 R", false)]
    [InlineData("false", false)]
    public void NamedSNullOriginalBytesMustActuallyContainNull(string value, bool expected)
    {
        var raw = "7 0 obj\n<< /Target << /D [99 0 R /Fit] /S " + value + " >> >>\nendobj\n8 0 obj\nnull\nendobj\n";
        const string parsed = "<< /Target << /D [99 0 R /Fit] /S null >> >>";
        var scanner = new CoreTokenScanner(new MemoryInputBytes(System.Text.Encoding.ASCII.GetBytes(parsed)), new StackDepthGuard(64), useLenientParsing: false);
        Assert.True(scanner.MoveNext());
        var owner = Assert.IsType<DictionaryToken>(scanner.CurrentToken);
        var inline = Assert.IsType<DictionaryToken>(owner.Data["Target"]);
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        stream.Position = 1;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckInlineDictionary(new(7, 0), new(XrefLocation.File(0), new(7, 0), owner), "Target", null, inline));
        Assert.Equal(1, stream.Position);
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("8 0 R", false)]
    [InlineData("false", false)]
    public void NamedNullOptionalOriginalBytesMustActuallyContainNull(string value, bool expected)
    {
        var raw = "7 0 obj\n<< /Target << /D [99 0 R /Fit] /Type " + value + " >> >>\nendobj\n8 0 obj\nnull\nendobj\n";
        const string parsed = "<< /Target << /D [99 0 R /Fit] /Type null >> >>";
        var scanner = new CoreTokenScanner(new MemoryInputBytes(System.Text.Encoding.ASCII.GetBytes(parsed)), new StackDepthGuard(64), useLenientParsing: false);
        Assert.True(scanner.MoveNext());
        var owner = Assert.IsType<DictionaryToken>(scanner.CurrentToken);
        var inline = Assert.IsType<DictionaryToken>(owner.Data["Target"]);
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        stream.Position = 1;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckInlineDictionary(new(7, 0), new(XrefLocation.File(0), new(7, 0), owner), "Target", null, inline));
        Assert.Equal(1, stream.Position);
    }

    [Fact]
    public void NamedNullOptionalFieldsConsumeOriginalWorkBudget()
    {
        using var stream = new MemoryStream(BuildGoToDictionary("<< /D [99 0 R /Fit] /Type null /Next null >>", true, false));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work)
        {
            var remaining = work;
            var original = new PdfPigNullActivationReader(stream, new(), () =>
            {
                if (remaining-- <= 0) throw new PdfInspectionLimitException("null-optionals-budget");
            }, CancellationToken.None);
            return new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
                new(), CancellationToken.None, _ => false, qualifyInlineDictionary: (owner, key, index, expected) =>
                    original.CheckInlineDictionary(owner, document.Structure.GetObject(owner), key, index, expected))
                .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        }
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void NamedDestinationNullOptionalsRetainMissingPage(bool inline, bool byteString, bool action)
    {
        var dictionary = "<< /D [99 0 R /Fit] /Type null /Next null " + (action ? "/S /GoTo" : "") + " >>";
        var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    public static IEnumerable<object[]> GoToDestinationCases()
    {
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
                foreach (var indirectD in new[] { false, true })
                    foreach (var typed in new[] { false, true }) yield return [inline, byteString, indirectD, typed];
    }

    [Theory]
    [MemberData(nameof(GoToDestinationCases))]
    public void NamedGoToDictionaryAllFormsKeepExactPageEvidence(bool inline, bool byteString, bool indirectD, bool typed)
    {
        foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
        {
            var array = "[" + page + " /XYZ null null 0]";
            var objectNumber = (byteString ? 9 : 8) + (inline ? 0 : 1);
            var destination = indirectD ? objectNumber + " 0 R" : array;
            var dictionary = "<< " + (typed ? "/Ty#70e /Action " : "") + "/D " + destination + " /#53 %action\n /Go#54o >>";
            var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString, indirectD ? [array] : []));
            Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
            var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
            if (page == "3 0 R") Assert.Empty(missing);
            else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
        }
    }

    [Theory]
    [InlineData("/S /GoToR")]
    [InlineData("/S /URI")]
    [InlineData("/S (GoTo)")]
    [InlineData("/S false")]
    [InlineData("/S 11 0 R")]
    [InlineData("/Type /Action")]
    [InlineData("/S /GoTo /Type /Other")]
    [InlineData("/S /GoTo /Type false")]
    [InlineData("/S /GoTo /Type 11 0 R")]
    [InlineData("/S /GoTo /Next false")]
    [InlineData("/S /GoTo /Next << /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("/S /GoTo /F (other.pdf)")]
    [InlineData("/S /GoTo /Custom true")]
    [InlineData("/S /GoTo /S /GoTo")]
    [InlineData("/S /GoTo /#53 /GoTo")]
    [InlineData("/S /URI /S /GoTo")]
    [InlineData("/S /GoTo /Type /Action /Type /Action")]
    [InlineData("/S /GoTo /Type /Other /Ty#70e /Action")]
    [InlineData("/S /GoTo /D [99 0 R /Fit]")]
    public void NamedGoToDictionaryUnqualifiedAttributesPreserveInventory(string attributes)
    {
        var dictionary = "<< /D [99 0 R /Fit] " + attributes + " >>";
        foreach (var inline in new[] { false, true })
            foreach (var byteString in new[] { false, true })
            {
                var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString));
                Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
                Assert.Empty(byteString ? index.MissingPageByteStrings : index.MissingPageNames);
            }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamedGoToInlineQualificationDoesNotBorrowEqualAction(bool invalidFirst)
    {
        const string valid = "<< /S /GoTo /Type /Action /D [99 0 R /Fit] >>";
        const string duplicate = "<< /S /GoTo /#53 /GoTo /Type /Action /D [99 0 R /Fit] >>";
        var first = invalidFirst ? duplicate : valid;
        var second = invalidFirst ? valid : duplicate;
        var names = Inspect(Build("/Dests 7 0 R", "<< /A " + first + " /B " + second + " >>"));
        Assert.True(names.NamesComplete);
        Assert.Equal(invalidFirst ? "B" : "A", Assert.Single(names.MissingPageNames));
        var strings = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(A) " + first + " (B) " + second + "] >>"));
        Assert.True(strings.ByteStringsComplete);
        Assert.Equal(invalidFirst ? "42" : "41", Assert.Single(strings.MissingPageByteStrings));
    }

    [Fact]
    public void NamedGoToDictionaryActionFieldsConsumeWorkBudget()
    {
        using var stream = new MemoryStream(BuildGoToDictionary("<< /D [99 0 R /Fit] /S /GoTo /Type /Action >>", true, false));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work)
        {
            var remaining = work;
            var original = new PdfPigNullActivationReader(stream, new(), () =>
            {
                if (remaining-- <= 0) throw new PdfInspectionLimitException("action-fields-budget");
            }, CancellationToken.None);
            return new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
                new(), CancellationToken.None, _ => false, qualifyInlineDictionary: (owner, key, index, expected) =>
                    original.CheckInlineDictionary(owner, document.Structure.GetObject(owner), key, index, expected))
                .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        }
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void NamedGoToDictionaryRetainsMissingPage(bool inline, bool byteString, bool typed)
    {
        var dictionary = "<< /S /GoTo " + (typed ? "/Type /Action " : "") + "/D [99 0 R /Fit] >>";
        var index = Inspect(BuildGoToDictionary(dictionary, inline, byteString));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    private static byte[] BuildGoToDictionary(string dictionary, bool inline, bool byteString, params string[] extra)
    {
        var objects = new List<string>();
        var value = inline ? dictionary : byteString ? "9 0 R" : "8 0 R";
        if (byteString) { objects.Add("<< /Dests 8 0 R >>"); objects.Add("<< /Names [(Missing) " + value + "] >>"); }
        else objects.Add("<< /Missing " + value + " >>");
        if (!inline) objects.Add(dictionary);
        objects.AddRange(extra);
        return Build(byteString ? "/Names 7 0 R" : "/Dests 7 0 R", objects.ToArray());
    }

    public static IEnumerable<object[]> NamedViewCases()
    {
        string[] views = ["Fit", "FitB", "FitH null", "FitV -10", "FitBH 20", "FitBV null", "FitR -10 -20 100 200", "XYZ null 10 0"];
        foreach (var view in views)
            for (var wrapper = 0; wrapper < 6; wrapper++)
                foreach (var byteString in new[] { false, true }) yield return [view, wrapper, byteString];
    }

    [Theory]
    [MemberData(nameof(NamedViewCases))]
    public void NamedViewAllWrappersRetainExactMissingPageEvidence(string view, int wrapper, bool byteString)
    {
        foreach (var page in new[] { "3 0 R", "99 0 R", "3 1 R" })
        {
            var index = Inspect(BuildNamedView("[" + page + " /" + view + "]", wrapper, byteString));
            Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
            var missing = byteString ? index.MissingPageByteStrings : index.MissingPageNames;
            if (page == "3 0 R") Assert.Empty(missing);
            else Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(missing));
        }
    }

    [Theory]
    [InlineData("FitB null")]
    [InlineData("FitH")]
    [InlineData("FitH null null")]
    [InlineData("FitV (0)")]
    [InlineData("FitBH false")]
    [InlineData("FitBV 9 0 R")]
    [InlineData("FitR 0 0 100")]
    [InlineData("FitR 0 0 100 100 0")]
    [InlineData("FitR null 0 100 100")]
    [InlineData("FitR 0 null 100 100")]
    [InlineData("FitR 0 0 null 100")]
    [InlineData("FitR 0 0 100 null")]
    [InlineData("FitR 0 0 0 100")]
    [InlineData("FitR 0 0 100 0")]
    [InlineData("FitR 100 0 0 100")]
    [InlineData("FitR 0 100 100 0")]
    [InlineData("FitR (0) 0 100 100")]
    [InlineData("XYZ null null")]
    [InlineData("XYZ null null null null")]
    [InlineData("XYZ (0) null 1")]
    [InlineData("XYZ null false 1")]
    [InlineData("XYZ null null -1")]
    [InlineData("XYZ null null (1)")]
    [InlineData("XYZ null null 9 0 R")]
    [InlineData("Unknown")]
    public void NamedViewInvalidParametersStayUnknownInAllWrappers(string view)
    {
        for (var wrapper = 0; wrapper < 6; wrapper++)
        {
            var index = Inspect(BuildNamedView("[99 0 R /" + view + "]", wrapper, true));
            Assert.True(index.ByteStringsComplete);
            Assert.Equal("4D697373696E67", Assert.Single(index.ByteStrings));
            Assert.Empty(index.MissingPageByteStrings);
        }
    }

    [Theory]
    [InlineData("XYZ null null null")]
    [InlineData("XYZ -10.5 null 0")]
    [InlineData("XYZ null -20.5 1.25")]
    [InlineData("FitH -25.5")]
    [InlineData("FitV null")]
    [InlineData("FitBH null")]
    [InlineData("FitBV 20.5")]
    [InlineData("FitR -1.5 -2.5 3.5 4.5")]
    public void NamedViewAcceptsQualifiedNullAndFiniteParameterBoundaries(string view)
    {
        var index = Inspect(BuildNamedView("[99 0 R /" + view + "]", 5, true));
        Assert.Equal("4D697373696E67", Assert.Single(index.MissingPageByteStrings));
    }

    [Theory]
    [InlineData("FitH", 2, double.NaN)]
    [InlineData("FitBH", 2, double.PositiveInfinity)]
    [InlineData("FitBV", 2, double.NegativeInfinity)]
    [InlineData("FitR", 2, double.NegativeInfinity)]
    [InlineData("FitR", 3, double.NaN)]
    [InlineData("FitR", 4, double.PositiveInfinity)]
    [InlineData("FitR", 5, double.PositiveInfinity)]
    [InlineData("XYZ", 2, double.NaN)]
    [InlineData("XYZ", 3, double.PositiveInfinity)]
    [InlineData("XYZ", 4, double.PositiveInfinity)]
    public void NamedViewNonfiniteFactsCannotAuthorizeMissingPage(string mode, int position, double number)
    {
        using var stream = new MemoryStream(BuildNamedView("[99 0 R /Fit]", 1, false));
        using var document = PdfDocument.Open(stream);
        IToken[] values = mode switch
        {
            "FitR" => [new IndirectReferenceToken(new(99, 0)), NameToken.Create(mode), new NumericToken(0), new NumericToken(0), new NumericToken(100), new NumericToken(100)],
            "XYZ" => [new IndirectReferenceToken(new(99, 0)), NameToken.Create(mode), NullToken.Instance, NullToken.Instance, NullToken.Instance],
            _ => [new IndirectReferenceToken(new(99, 0)), NameToken.Create(mode), NullToken.Instance]
        };
        values[position] = new NumericToken(number);
        var pageChecks = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            return reference.ObjectNumber == 8 ? new ObjectToken(source.Position, reference, new ArrayToken(values)) : source;
        }, (_, _) => true, new(), CancellationToken.None, _ => { pageChecks++; return false; }, (_, _) => true);
        var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
        Assert.Equal(0, pageChecks);
    }

    private static byte[] BuildNamedView(string array, int wrapper, bool byteString, params string[] parameters)
    {
        var valueObject = byteString ? 9 : 8;
        var extra = new List<string>();
        var value = wrapper switch
        {
            0 => array,
            1 or 2 or 3 => valueObject + " 0 R",
            4 => "<< /D " + array + " >>",
            5 => "<< /D " + valueObject + " 0 R >>",
            _ => throw new ArgumentOutOfRangeException(nameof(wrapper))
        };
        if (byteString) { extra.Add("<< /Dests 8 0 R >>"); extra.Add("<< /Names [(Missing) " + value + "] >>"); }
        else extra.Add("<< /Missing " + value + " >>");
        if (wrapper is 1 or 5) extra.Add(array);
        if (wrapper == 2) extra.Add("<< /D " + array + " >>");
        if (wrapper == 3) { extra.Add("<< /D " + (valueObject + 1) + " 0 R >>"); extra.Add(array); }
        extra.AddRange(parameters);
        return Build(byteString ? "/Names 7 0 R" : "/Dests 7 0 R", extra.ToArray());
    }

    [Theory]
    [InlineData("FitB", false)]
    [InlineData("FitB", true)]
    [InlineData("FitH null", false)]
    [InlineData("FitH null", true)]
    [InlineData("FitV -10", false)]
    [InlineData("FitV -10", true)]
    [InlineData("FitBH 20", false)]
    [InlineData("FitBH 20", true)]
    [InlineData("FitBV null", false)]
    [InlineData("FitBV null", true)]
    [InlineData("FitR -10 -20 100 200", false)]
    [InlineData("FitR -10 -20 100 200", true)]
    [InlineData("XYZ null 10 0", false)]
    [InlineData("XYZ null 10 0", true)]
    public void NamedStandardViewRetainsMissingPage(string view, bool byteString)
    {
        var array = "[99 0 R /" + view + "]";
        var index = Inspect(byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>")
            : Build("/Dests 7 0 R", "<< /Missing " + array + " >>"));
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing", Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[99 0 R /Fit null]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[0 /Fit]")]
    [InlineData("10 0 R")]
    [InlineData("9 0 R")]
    [InlineData("<< /D 10 0 R >>")]
    public void InlineIndirectDUnsupportedArrayRemainsUnknown(string value)
    {
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>",
            "<< /Names [(Missing) << /D 9 0 R >>] >>", value, "[99 0 R /Fit]"));
        Assert.True(index.ByteStringsComplete);
        Assert.Equal("4D697373696E67", Assert.Single(index.ByteStrings));
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlineIndirectDOriginalLocationRejectsEqualDuplicateKeys(bool duplicateFirst)
    {
        const string valid = "<< /#44 9 0 R >>";
        const string duplicate = "<< /D 9 0 R /#44 9 0 R >>";
        var first = duplicateFirst ? duplicate : valid;
        var second = duplicateFirst ? valid : duplicate;
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>",
            "<< /Names [(A) " + first + " (B) " + second + "] >>", "[99 0 R /Fit]"));
        Assert.True(index.ByteStringsComplete);
        Assert.Equal(duplicateFirst ? "42" : "41", Assert.Single(index.MissingPageByteStrings));
    }

    [Theory]
    [InlineData("9 0 R", true)]
    [InlineData("9 1 R", false)]
    [InlineData("10 0 R", false)]
    public void InlineOriginalDReferenceMustMatchExpectedBytes(string reference, bool expected)
    {
        var raw = "7 0 obj\n<< /Target << /D " + reference + " >> >>\nendobj\n";
        var expectedRaw = "<< /Target << /D 9 0 R >> >>";
        var scanner = new CoreTokenScanner(new MemoryInputBytes(System.Text.Encoding.ASCII.GetBytes(expectedRaw)), new StackDepthGuard(64), useLenientParsing: false);
        Assert.True(scanner.MoveNext());
        var owner = Assert.IsType<DictionaryToken>(scanner.CurrentToken);
        var inline = Assert.IsType<DictionaryToken>(owner.Data["Target"]);
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        stream.Position = 2;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckInlineDictionary(new(7, 0), new(XrefLocation.File(0), new(7, 0), owner), "Target", null, inline));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [InlineData("inline-false")]
    [InlineData("missing-array-qualifier")]
    [InlineData("array-false")]
    [InlineData("wrong-generation")]
    [InlineData("read-null")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("read-changed")]
    [InlineData("qualification-io")]
    [InlineData("qualification-limit")]
    public void InlineIndirectDArrayCallbacksKeepInventoryAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B << /D 8 0 R >> >>", "[99 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var arrayReads = 0; var arrayQualifications = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 8) return source;
            arrayReads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "read-changed") throw new PackageInputChangedException("inline-D-read");
            if (scenario == "read-null") return null;
            return scenario == "wrong-generation" ? new ObjectToken(source.Position, new(8, 1), source.Data) : source;
        }, (_, _) => true, new(), cancellation.Token, _ => false,
            scenario == "missing-array-qualifier" ? null : (_, _) =>
            {
                arrayQualifications++;
                if (scenario == "qualification-cancel") cancellation.Cancel();
                if (scenario == "qualification-io") throw new IOException("inline-D-array");
                if (scenario == "qualification-limit") throw new PdfInspectionLimitException("inline-D-array-budget");
                return scenario != "array-false";
            }, (_, _, _, _) => scenario != "inline-false");
        if (scenario.EndsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "read-changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "qualification-io" or "qualification-limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario is "inline-false" or "missing-array-qualifier" ? 0 : 1, arrayReads);
        Assert.Equal(scenario.StartsWith("qualification-", StringComparison.Ordinal) || scenario == "array-false" ? 1 : 0, arrayQualifications);
    }

    [Fact]
    public void InlineIndirectDArrayMustFitItsOwnOriginalWindow()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing << /D 8 0 R >> >>", new string(' ', 4096) + "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Fact]
    public void InlineIndirectDWorkBudgetCoversBothQualificationSteps()
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /Missing << /D 8 0 R >> >>", "[99 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false,
            (_, _) => true, (_, _, _, _) => true).Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [3 0 R /Fit] /D [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /#44 [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /S /GoToR >>")]
    [InlineData("<< /D [99 0 R /XYZ null null -1] >>")]
    [InlineData("<< /D [99 0 R /Fit null] >>")]
    [InlineData("<< /D 9 0 R /D null >>")]
    [InlineData("<< /D << /D [99 0 R /Fit] >> >>")]
    [InlineData("<< /D null >>")]
    public void InlineDestinationUnqualifiedShapesPreserveKeys(string value)
    {
        var nameIndex = Inspect(Build("/Dests 7 0 R", "<< /Missing " + value + " >>", "null", "[99 0 R /Fit]"));
        Assert.True(nameIndex.NamesComplete);
        Assert.Equal("Missing", Assert.Single(nameIndex.Names));
        Assert.Empty(nameIndex.MissingPageNames);
        var stringIndex = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + value + "] >>", "[99 0 R /Fit]"));
        Assert.True(stringIndex.ByteStringsComplete);
        Assert.Equal("4D697373696E67", Assert.Single(stringIndex.ByteStrings));
        Assert.Empty(stringIndex.MissingPageByteStrings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlineQualificationUsesExactLocationNotEqualDictionary(bool duplicateFirst)
    {
        const string valid = "<< /D [99 0 R /Fit] >>";
        const string duplicate = "<< /D [99 0 R /Fit] /D [99 0 R /Fit] >>";
        var first = duplicateFirst ? duplicate : valid;
        var second = duplicateFirst ? valid : duplicate;
        var names = Inspect(Build("/Dests 7 0 R", "<< /A " + first + " /B " + second + " >>"));
        Assert.True(names.NamesComplete);
        Assert.Equal(duplicateFirst ? "B" : "A", Assert.Single(names.MissingPageNames));
        var strings = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(A) " + first + " (B) " + second + "] >>"));
        Assert.True(strings.ByteStringsComplete);
        Assert.Equal(duplicateFirst ? "42" : "41", Assert.Single(strings.MissingPageByteStrings));
    }

    [Fact]
    public void InlineArrayPositionCountsIndirectReferencesAsOneValue()
    {
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>",
            "<< /Names [(A) 9 0 R (B) << /#44 %comment\n [99 0 R /Fit] >>] >>", "[3 0 R /Fit]"));
        Assert.True(index.ByteStringsComplete);
        Assert.Equal("42", Assert.Single(index.MissingPageByteStrings));
    }

    [Theory]
    [InlineData("Target", null, true)]
    [InlineData("Other", null, false)]
    [InlineData("Target", 0, false)]
    [InlineData("Names", null, false)]
    [InlineData("Names", -1, false)]
    [InlineData("Names", 0, false)]
    [InlineData("Names", 1, true)]
    [InlineData("Names", 2, false)]
    public void InlineOriginalQualifierBindsSpecifiedPath(string key, int? position, bool expected)
    {
        const string raw = "7 0 obj\n<< /Other 9 0 R /Target << /D [99 0 R /Fit] >> /Names [(A) << /D [99 0 R /Fit] >>] >>\nendobj\n";
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        var scanner = new CoreTokenScanner(new MemoryInputBytes(System.Text.Encoding.ASCII.GetBytes(raw)), new StackDepthGuard(64), useLenientParsing: false);
        for (var i = 0; i < 4; i++) Assert.True(scanner.MoveNext());
        var owner = Assert.IsType<DictionaryToken>(scanner.CurrentToken);
        var inline = Assert.IsType<DictionaryToken>(owner.Data["Target"]);
        var source = new ObjectToken(XrefLocation.File(0), new(7, 0), owner);
        stream.Position = 3;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckInlineDictionary(new(7, 0), source, key, position, inline));
        Assert.Equal(3, stream.Position);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("cancel-return")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("missing-callback")]
    public void InlineCallbackFailurePreservesInventoryAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B << /D [99 0 R /Fit] >> >>"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
            new(), cancellation.Token, _ => false, qualifyInlineDictionary: scenario == "missing-callback" ? null : (owner, key, index, _) =>
            {
                Assert.Equal(new IndirectReference(7, 0), owner);
                Assert.Equal("B", key); Assert.Null(index);
                if (scenario == "cancel-return") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("inline-qualification");
                if (scenario == "io") throw new IOException("Inline bytes unavailable.");
                if (scenario == "limit") throw new PdfInspectionLimitException("Inline byte budget.");
                return false;
            });
        if (scenario == "cancel-return") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete); Assert.Equal(2, index.Names.Count);
            if (scenario is "io" or "limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
    }

    [Fact]
    public void InlineOriginalWindowCannotUsePartialOwnerDictionary()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing << " + new string(' ', 4096) + "/D [99 0 R /Fit] >> >>"));
        Assert.False(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Fact]
    public void InlineQualificationConsumesSupplementaryWorkBudget()
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A << /D [99 0 R /Fit] >> >>"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false,
            qualifyInlineDictionary: (_, _, _, _) => true).Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 64).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Empty(limited.MissingPageNames);
    }
    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[99 0 R /Fit null]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[0 /Fit]")]
    [InlineData("10 0 R")]
    [InlineData("9 0 R")]
    [InlineData("8 0 R")]
    [InlineData("<< /D 10 0 R >>")]
    [InlineData("null")]
    public void DictionaryIndirectDUnsupportedValuesRemainUnknown(string arrayValue)
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "<< /D 9 0 R >>", arrayValue, "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Equal("Missing", Assert.Single(index.Names));
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("<< /D 9 0 R /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [3 0 R /Fit] /#44 9 0 R >>")]
    [InlineData("<< /D 9 0 R /D 9 0 R >>")]
    [InlineData("<< /D 9 0 R /S /GoToR >>")]
    [InlineData("<< /D 8 0 R >>")]
    public void DictionaryIndirectDRequiresUniqueOriginalDictionary(string dictionary)
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", dictionary, "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Fact]
    public void DictionaryIndirectDRequiresOriginalArrayWindow()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "<< /D 9 0 R >>",
            new string(' ', 4096) + "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("dictionary-false")]
    [InlineData("array-false")]
    [InlineData("no-array-qualifier")]
    [InlineData("wrong-number")]
    [InlineData("wrong-generation")]
    [InlineData("read-null")]
    [InlineData("read-cancel")]
    [InlineData("qualification-cancel")]
    [InlineData("read-changed")]
    [InlineData("qualification-changed")]
    [InlineData("read-io")]
    [InlineData("qualification-limit")]
    public void DictionaryIndirectDCallbacksKeepInventoryAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B 8 0 R >>", "<< /D 9 0 R >>", "[99 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var arrayReads = 0;
        var arrayQualifications = 0;
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 9) return source;
            arrayReads++;
            if (scenario == "read-cancel") cancellation.Cancel();
            if (scenario == "read-changed") throw new PackageInputChangedException("D-array-read");
            if (scenario == "read-io") throw new IOException("D-array-unavailable");
            if (scenario == "read-null") return null;
            if (scenario is "wrong-number" or "wrong-generation")
                return new ObjectToken(source.Position, new(scenario == "wrong-number" ? 99 : 9, scenario == "wrong-generation" ? 1 : 0), source.Data);
            return source;
        }, (reference, _) => reference.ObjectNumber != 8 || scenario != "dictionary-false",
            new(), cancellation.Token, _ => false, scenario == "no-array-qualifier" ? null : (_, _) =>
            {
                arrayQualifications++;
                if (scenario == "qualification-cancel") cancellation.Cancel();
                if (scenario == "qualification-changed") throw new PackageInputChangedException("D-array-qualification");
                if (scenario == "qualification-limit") throw new PdfInspectionLimitException("D-array-budget");
                return scenario != "array-false";
            });
        if (scenario.EndsWith("cancel", StringComparison.Ordinal))
            Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario.EndsWith("changed", StringComparison.Ordinal))
            Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete);
            Assert.Equal(2, index.Names.Count);
            if (scenario is "read-io" or "qualification-limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
        Assert.Equal(scenario is "dictionary-false" or "no-array-qualifier" ? 0 : 1, arrayReads);
        Assert.Equal(scenario.StartsWith("qualification-", StringComparison.Ordinal) || scenario == "array-false" ? 1 : 0, arrayQualifications);
    }

    [Fact]
    public void DictionaryIndirectDWorkBudgetCoversBothQualificationSteps()
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "<< /D 9 0 R >>", "[99 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false, (_, _) => true)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 128).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Equal("Missing", Assert.Single(limited.Names));
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nendobj\n", true)]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nendobj%comment", true)]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nendobj", false)]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nendobjX\n", false)]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nnull endobj\n", false)]
    [InlineData("8 0 obj\n[99 0 R /Fit]\nstream\n", false)]
    [InlineData("8 0 obj\n[3 0 R /Fit]\nendobj\n", false)]
    [InlineData("8 0 obj\n[99 1 R /Fit]\nendobj\n", false)]
    [InlineData("8 0 obj\n[99 0 R /Fit null]\nendobj\n", false)]
    [InlineData("8 1 obj\n[99 0 R /Fit]\nendobj\n", false)]
    [InlineData("9 0 obj\n[99 0 R /Fit]\nendobj\n", false)]
    [InlineData(" 8 0 obj\n[99 0 R /Fit]\nendobj\n", false)]
    public void NamedArrayOriginalBytesMustBindCompleteObject(string raw, bool expected)
    {
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        var array = new ArrayToken([new IndirectReferenceToken(new(99, 0)), NameToken.Create("Fit")]);
        var source = new ObjectToken(XrefLocation.File(0), new(8, 0), array);
        stream.Position = 1;
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        Assert.Equal(expected, original.CheckArray(new(8, 0), source, array));
        Assert.Equal(1, stream.Position);
    }

    [Theory]
    [InlineData("source-id")]
    [InlineData("source-data")]
    [InlineData("offset")]
    [InlineData("window")]
    [InlineData("bytes")]
    [InlineData("cancel")]
    [InlineData("changed")]
    public void NamedArrayOriginalQualificationKeepsIdentityBudgetsAndTerminalFailures(string scenario)
    {
        var raw = "8 0 obj\n" + (scenario == "window" ? new string(' ', 4096) : "") + "[99 0 R /Fit]\nendobj\n";
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw));
        using var cancellation = new CancellationTokenSource();
        var array = new ArrayToken([new IndirectReferenceToken(new(99, 0)), NameToken.Create("Fit")]);
        var source = new ObjectToken(XrefLocation.File(scenario == "offset" ? 1 : 0), new(scenario == "source-id" ? 9 : 8, 0),
            scenario == "source-data" ? NullToken.Instance : array);
        var limits = scenario == "bytes" ? new PackageReadLimits { MaxFileBytes = 10 } : new();
        stream.Position = 2;
        var original = new PdfPigNullActivationReader(stream, limits, () =>
        {
            if (scenario == "cancel") { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); }
            if (scenario == "changed") throw new PackageInputChangedException("array-original-fixture");
        }, cancellation.Token);
        if (scenario == "cancel") Assert.ThrowsAny<OperationCanceledException>(() => original.CheckArray(new(8, 0), source, array));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => original.CheckArray(new(8, 0), source, array));
        else Assert.False(original.CheckArray(new(8, 0), source, array));
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[99 0 R /Fit null]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[0 /Fit]")]
    [InlineData("9 0 R")]
    [InlineData("8 0 R")]
    [InlineData("<< /D 9 0 R /S /GoToR >>")]
    public void NamedArrayUnsupportedShapesRemainUnknown(string value)
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", value, "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Equal("Missing", Assert.Single(index.Names));
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("cancel-false")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("none")]
    public void NamedArrayCallbackFailurePreservesInventoryAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B 8 0 R >>", "[99 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
            new(), cancellation.Token, _ => false, scenario == "none" ? null : (_, _) =>
            {
                if (scenario == "cancel-false") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("array-callback-fixture");
                if (scenario == "io") throw new IOException("Original array unavailable.");
                if (scenario == "limit") throw new PdfInspectionLimitException("Original array budget.");
                return false;
            });
        if (scenario == "cancel-false") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete);
            Assert.Equal(2, index.Names.Count);
            if (scenario is "io" or "limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void NamedIndirectArrayFitRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "[" + page + " /Fit]")
            : Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "[" + page + " /Fit]");
        var index = Inspect(bytes);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void NamedDictionaryIndirectArrayFitRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D 10 0 R >>", "[" + page + " /Fit]")
            : Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "<< /D 9 0 R >>", "[" + page + " /Fit]");
        var index = Inspect(bytes);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void NamedInlineIndirectDFitRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[" + page + " /Fit]")
            : Build("/Dests 7 0 R", "<< /Missing << /D 8 0 R >> >>", "[" + page + " /Fit]");
        var index = Inspect(bytes);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void NamedInlineDictionaryFitRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [" + page + " /Fit] >>] >>")
            : Build("/Dests 7 0 R", "<< /Missing << /D [" + page + " /Fit] >> >>");
        var index = Inspect(bytes);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void NamedDictionaryFitRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D [" + page + " /Fit] >>")
            : Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", "<< /D [" + page + " /Fit] >>");
        var index = Inspect(bytes);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [3 0 R /Fit] /D [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /#44 [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /S /GoToR >>")]
    [InlineData("<< /D null >>")]
    [InlineData("<< /D (Missing) >>")]
    [InlineData("<< /D [0 /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit null] >>")]
    [InlineData("<< /D [99 0 R /XYZ null null -1] >>")]
    [InlineData("<< /D 9 0 R /D null >>")]
    [InlineData("<< /D << /D [99 0 R /Fit] >> >>")]
    [InlineData("<< >>")]
    [InlineData("9 0 R")]
    [InlineData("8 0 R")]
    [InlineData("[3 0 R /Fit]")]
    public void NamedDictionaryUnqualifiedValuesPreserveKeysWithoutMissingPages(string destination)
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>", destination, "[99 0 R /Fit]"));
        Assert.True(index.NamesComplete);
        Assert.Equal("Missing", Assert.Single(index.Names));
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("9 1 R")]
    [InlineData("99 0 R")]
    public void NamedDictionaryReferenceIdentityMustMatch(string reference)
    {
        var tree = "<< /Names [(Missing) " + reference + "] >>";
        using var stream = new MemoryStream(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", tree, "<< /D [99 0 R /Fit] >>"));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.NotNull(facts.Basics.ParseError);
        Assert.Null(facts.NamedDestinationIndex);
        var index = InspectOriginalWithPages(_ => false, "/Names 7 0 R", "<< /Dests 8 0 R >>", tree, "<< /D [99 0 R /Fit] >>");
        Assert.True(index.ByteStringsComplete);
        Assert.Equal("4D697373696E67", Assert.Single(index.ByteStrings));
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Fact]
    public void NamedDictionaryMustFitOriginalQualificationWindow()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Missing 8 0 R >>",
            "<< " + new string(' ', 4096) + "/D [99 0 R /Fit] >>"));
        Assert.True(index.NamesComplete);
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamedDictionaryLateIndexConflictDoesNotPublishMissingPages(bool byteString)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(B) 9 0 R (A) 9 0 R] >>", "<< /D [99 0 R /Fit] >>")
            : Build("/Dests 7 0 R", "<< /Missing 8 0 R /Missing 8 0 R >>", "<< /D [99 0 R /Fit] >>");
        var index = Inspect(bytes);
        Assert.False(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Empty(byteString ? index.MissingPageByteStrings : index.MissingPageNames);
    }

    [Theory]
    [InlineData("qualification-false")]
    [InlineData("wrong-object")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("cancel-read")]
    [InlineData("cancel-qualification")]
    [InlineData("changed")]
    public void NamedDictionaryCallbacksPreserveKeysAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B 8 0 R >>", "<< /D [99 0 R /Fit] >>"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigNamedDestinationIndexReader(reference =>
        {
            var source = document.Structure.GetObject(reference);
            if (reference.ObjectNumber != 8) return source;
            if (scenario == "io") throw new IOException("Dictionary unavailable.");
            if (scenario == "limit") throw new PdfInspectionLimitException("Dictionary budget.");
            if (scenario == "changed") throw new PackageInputChangedException("dictionary-fixture");
            if (scenario == "cancel-read") cancellation.Cancel();
            return scenario == "wrong-object" ? new ObjectToken(source.Position, new(88, 0), source.Data) : source;
        }, (reference, _) =>
        {
            if (reference.ObjectNumber != 8) return true;
            if (scenario == "cancel-qualification") cancellation.Cancel();
            return scenario != "qualification-false";
        }, new(), cancellation.Token, _ => false);
        if (scenario.StartsWith("cancel", StringComparison.Ordinal))
            Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "changed")
            Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete);
            Assert.Equal(2, index.Names.Count);
            if (scenario is "io" or "limit") Assert.Empty(index.MissingPageNames);
            else Assert.Equal("A", Assert.Single(index.MissingPageNames));
        }
    }

    [Fact]
    public void NamedDictionarySupplementaryWorkIsBoundedAfterKeyInventory()
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A 8 0 R >>", "<< /D [99 0 R /Fit] >>"));
        using var document = PdfDocument.Open(stream);
        PdfNamedDestinationIndex Read(int work) => new PdfPigNamedDestinationIndexReader(document.Structure.GetObject,
            (_, _) => true, new() { MaxPdfObjects = work }, CancellationToken.None, _ => false)
            .Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        var sufficient = Enumerable.Range(1, 64).First(work => Read(work).MissingPageNames.Count == 1);
        var limited = Read(sufficient - 1);
        Assert.True(limited.NamesComplete);
        Assert.Equal("A", Assert.Single(limited.Names));
        Assert.Empty(limited.MissingPageNames);
    }

    [Theory]
    [InlineData(false, "99 0 R")]
    [InlineData(true, "99 0 R")]
    [InlineData(false, "3 1 R")]
    [InlineData(true, "3 1 R")]
    public void CompleteNamedFitDestinationRetainsMissingPage(bool byteString, string page)
    {
        var bytes = byteString
            ? Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Missing) [" + page + " /Fit]] >>")
            : Build("/Dests 7 0 R", "<< /Missing [" + page + " /Fit] >>");
        using var stream = new MemoryStream(bytes);
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        var index = Assert.IsType<PdfNamedDestinationIndex>(facts.NamedDestinationIndex);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        Assert.Equal(byteString ? "4D697373696E67" : "Missing",
            Assert.Single(byteString ? index.MissingPageByteStrings : index.MissingPageNames));
    }

    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[99 0 R /Fit null]")]
    [InlineData("<< /D [99 0 R /XYZ null null -1] >>")]
    [InlineData("8 0 R")]
    public void OtherNamedValuesDoNotAssertMissingPage(string destination)
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Target " + destination + " >>", "[99 0 R /XYZ null null -1]"));
        Assert.True(index.NamesComplete);
        Assert.Equal("Target", Assert.Single(index.Names));
        Assert.Empty(index.MissingPageNames);
    }

    [Fact]
    public void OriginalPageDictionaryConflictCannotAuthorizeMissingPage()
    {
        var source = System.Text.Encoding.ASCII.GetString(Build("/Dests 7 0 R", "<< /Missing [99 0 R /Fit] >>"));
        const string mediaBox = "/MediaBox [0 0 612 792]";
        var replacement = "/Parent 2 0 R".PadRight(mediaBox.Length);
        Assert.Contains(mediaBox, source, StringComparison.Ordinal);
        var index = Inspect(System.Text.Encoding.ASCII.GetBytes(source.Replace(mediaBox, replacement, StringComparison.Ordinal)));
        Assert.True(index.NamesComplete);
        Assert.Equal("Missing", Assert.Single(index.Names));
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData("<< /Names [(B) [99 0 R /Fit] (A) [99 0 R /Fit]] >>")]
    [InlineData("<< /Names [(A) [99 0 R /Fit] (A) [99 0 R /Fit]] >>")]
    public void IncompleteNameTreeRevokesMissingPageCandidates(string tree)
    {
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", tree));
        Assert.False(index.ByteStringsComplete);
        Assert.Empty(index.MissingPageByteStrings);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("present")]
    [InlineData("missing")]
    [InlineData("cancel-return")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    public void PageQualificationKeepsInventoryAndPropagatesTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /Missing [99 0 R /Fit] >>"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
            new(), cancellation.Token, _ =>
            {
                if (scenario == "cancel-return") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("named-page-fixture");
                if (scenario == "io") throw new IOException("Page tree unavailable.");
                if (scenario == "limit") throw new PdfInspectionLimitException("Page tree budget.");
                return scenario == "unknown" ? null : scenario == "present";
            });
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "cancel-return") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.True(index.NamesComplete);
            Assert.Equal("Missing", Assert.Single(index.Names));
            if (scenario == "missing") Assert.Equal("Missing", Assert.Single(index.MissingPageNames));
            else Assert.Empty(index.MissingPageNames);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterPageQualificationFailureRevokesOnlySupplementaryFacts(bool limit)
    {
        using var stream = new MemoryStream(Build("/Dests 7 0 R", "<< /A [98 0 R /Fit] /B [99 0 R /Fit] >>"));
        using var document = PdfDocument.Open(stream);
        var calls = 0;
        var reader = new PdfPigNamedDestinationIndexReader(document.Structure.GetObject, (_, _) => true,
            new(), CancellationToken.None, _ =>
            {
                if (++calls == 1) return false;
                if (limit) throw new PdfInspectionLimitException("Later page qualification budget.");
                throw new IOException("Later page qualification failure.");
            });
        var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        Assert.Equal(2, calls);
        Assert.True(index.NamesComplete);
        Assert.Equal(2, index.Names.Count);
        Assert.Empty(index.MissingPageNames);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void PdfDocEncodingDiacriticBytesRemainUnqualified(int value)
    {
        var literal = new StringToken(new[] { (byte)value });
        Assert.Null(PdfPigNamedDestinationKeyReader.Read(literal, 1024, () => { }));
        var escaped = "\\" + Convert.ToString(value, 8).PadLeft(3, '0');
        var index = InspectOriginal("/Names 7 0 R", "<< /Dests 8 0 R >>",
            "<< /Names [(" + escaped + ") [3 0 R /Fit]] >>");
        Assert.False(index.ByteStringsComplete);
        Assert.Empty(index.ByteStrings);
    }

    [Theory]
    [InlineData("self")]
    [InlineData("ancestor")]
    [InlineData("odd-pairs")]
    public void MalformedNameTreesReturnUnknownThroughFullInspector(string scenario)
    {
        var bytes = scenario switch
        {
            "self" => Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [8 0 R] >>"),
            "ancestor" => Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [9 0 R] >>",
                "<< /Limits [(A) (A)] /Kids [8 0 R] >>"),
            _ => Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(A)] >>")
        };
        using var stream = new MemoryStream(bytes);
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(1, facts.Basics.PageCount);
        var index = Assert.IsType<PdfNamedDestinationIndex>(facts.NamedDestinationIndex);
        Assert.False(index.ByteStringsComplete);
        Assert.Empty(index.ByteStrings);
        using var publicationStream = new MemoryStream(bytes);
        var publication = new RATools.Infrastructure.Publishing.Validation.Pdf.PdfPigPdfInspector()
            .Inspect(publicationStream, "m5/report.pdf");
        Assert.Null(publication.ParseError);
        Assert.Equal(1, publication.PageCount);
    }

    [Fact]
    public void CyclicNameTreeDoesNotOverrideCancellation()
    {
        using var stream = new MemoryStream(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [8 0 R] >>"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageInspector()
            .Inspect(stream, "0001/report.pdf", new(), cancellation.Token));
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("dictionary")]
    [InlineData("single-node")]
    [InlineData("multi-node")]
    public void CompleteOriginalDestinationContainersProduceSeparateIndexes(string scenario)
    {
        var bytes = scenario switch
        {
            "dictionary" => Build("/Dests 7 0 R", "<< /Alpha [3 0 R /Fit] /Beta [3 0 R /Fit] >>"),
            "single-node" => Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [(Alpha) [3 0 R /Fit] (Beta) [3 0 R /Fit]] >>"),
            "multi-node" => Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [9 0 R 10 0 R] >>",
                "<< /Limits [(Alpha) (Alpha)] /Names [(Alpha) [3 0 R /Fit]] >>",
                "<< /Limits [(Beta) (Beta)] /Names [(Beta) [3 0 R /Fit]] >>"),
            _ => Build("")
        };
        using var stream = new MemoryStream(bytes);
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var index = Assert.IsType<PdfNamedDestinationIndex>(facts.NamedDestinationIndex);
        Assert.True(index.NamesComplete); Assert.True(index.ByteStringsComplete);
        Assert.Equal(scenario == "dictionary" ? ["Alpha", "Beta"] : Array.Empty<string>(), index.Names);
        Assert.Equal(scenario is "single-node" or "multi-node" ? ["416C706861", "42657461"] : Array.Empty<string>(), index.ByteStrings);
    }

    [Theory]
    [InlineData("(Alpha)", "416C706861")]
    [InlineData("(\\101lpha)", "416C706861")]
    [InlineData("<416c706861>", "416C706861")]
    [InlineData("<FEFF0041006C007000680061>", "FEFF0041006C007000680061")]
    [InlineData("<80>", "80")]
    [InlineData("<00>", "00")]
    public void StringIndexRetainsQualifiedByteIdentity(string rawKey, string expected)
    {
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Names [" + rawKey + " [3 0 R /Fit]] >>"));
        Assert.True(index.ByteStringsComplete);
        Assert.Equal(expected, Assert.Single(index.ByteStrings));
    }

    [Theory]
    [InlineData("/Dests << /Alpha [3 0 R /Fit] >>", false, true)]
    [InlineData("/Dests null", false, true)]
    [InlineData("/Dests 99 0 R", false, true)]
    [InlineData("/Names null", true, false)]
    [InlineData("/Names << /Dests << /Names [] >> >>", true, false)]
    [InlineData("/Names 99 0 R", true, false)]
    [InlineData("/Pages 2 0 R", false, false)]
    public void UnqualifiedContainersDoNotPublishCompleteEmptyIndexes(string catalog, bool names, bool strings)
    {
        var index = InspectOriginal(catalog);
        Assert.Equal(names, index.NamesComplete);
        Assert.Equal(strings, index.ByteStringsComplete);
        Assert.Empty(index.Names); Assert.Empty(index.ByteStrings);
    }

    [Theory]
    [InlineData("<< /Alpha [3 0 R /Fit] /Alpha [3 0 R /Fit] >>")]
    [InlineData("<< /Alpha [3 0 R /Fit] /Al#70ha [3 0 R /Fit] >>")]
    [InlineData("<< /Alpha false >>")]
    [InlineData("<< /Al#80pha [3 0 R /Fit] >>")]
    public void OriginalNameDictionaryMustBeUniqueAndKnown(string dictionary)
    {
        var index = InspectOriginal("/Dests 7 0 R", dictionary);
        Assert.False(index.NamesComplete); Assert.Empty(index.Names);
        Assert.True(index.ByteStringsComplete);
    }

    [Fact]
    public void NameObjectNullIsOmittedAndOtherNamesRemainCaseSensitive()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /Alpha [3 0 R /Fit] /alpha [3 0 R /Fit] /Absent null >>"));
        Assert.True(index.NamesComplete);
        Assert.Collection(index.Names, name => Assert.Equal("Alpha", name), name => Assert.Equal("alpha", name));
    }

    [Theory]
    [InlineData("<< /Names [] >>", true)]
    [InlineData("<< /Names [(A) [3 0 R /Fit] (AB) [3 0 R /Fit]] >>", true)]
    [InlineData("<< /Names [(B) [3 0 R /Fit] (A) [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [(A) [3 0 R /Fit] <41> [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [(A) [3 0 R /Fit] (B)] >>", false)]
    [InlineData("<< /Names [/A [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [() [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [(\\200) [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [(A) null] >>", false)]
    [InlineData("<< /Names [] /Names [] >>", false)]
    [InlineData("<< /Names [] /Kids [] >>", false)]
    [InlineData("<< /Names [] /Limits [(A) (A)] >>", false)]
    [InlineData("<< /Kids [] >>", false)]
    [InlineData("<< /Kids [8 0 R] >>", false)]
    [InlineData("<< /Kids [99 0 R] >>", false)]
    public void NameTreeRootRequiresCompleteSortedUniquePairs(string root, bool expected)
    {
        var index = InspectOriginal("/Names 7 0 R", "<< /Dests 8 0 R >>", root);
        Assert.True(index.NamesComplete);
        Assert.Equal(expected, index.ByteStringsComplete);
        if (!expected) Assert.Empty(index.ByteStrings);
    }

    [Theory]
    [InlineData("<< /Limits [(Beta) (Beta)] /Names [(Beta) [3 0 R /Fit]] >>", true)]
    [InlineData("<< /Limits [(Beta) (Beta)] /Names [(Gamma) [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Limits [(Alpha) (Alpha)] /Names [(Alpha) [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Names [(Beta) [3 0 R /Fit]] >>", false)]
    [InlineData("<< /Limits [(Beta) (Beta)] /Names [] >>", false)]
    [InlineData("<< /Limits [(Beta) (Beta)] /Kids [8 0 R] >>", false)]
    public void EveryChildMustMatchLimitsAndDisjointOrderedRanges(string second, bool expected)
    {
        var index = InspectOriginal("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [9 0 R 10 0 R] >>",
            "<< /Limits [(Alpha) (Alpha)] /Names [(Alpha) [3 0 R /Fit]] >>", second);
        Assert.Equal(expected, index.ByteStringsComplete);
        if (!expected) Assert.Empty(index.ByteStrings);
    }

    [Fact]
    public void IntermediateLimitsCoverAllDescendants()
    {
        var index = Inspect(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [9 0 R] >>",
            "<< /Limits [(A) (B)] /Kids [10 0 R 11 0 R] >>",
            "<< /Limits [(A) (A)] /Names [(A) [3 0 R /Fit]] >>",
            "<< /Limits [(B) (B)] /Names [(B) [3 0 R /Fit]] >>"));
        Assert.True(index.ByteStringsComplete);
        Assert.Collection(index.ByteStrings, key => Assert.Equal("41", key), key => Assert.Equal("42", key));
    }

    [Fact]
    public void IncompleteStringTreeDoesNotEraseCompleteNameObjectIndex()
    {
        var index = InspectOriginal("/Dests 7 0 R /Names 8 0 R", "<< /Alpha [3 0 R /Fit] >>",
            "<< /Dests 9 0 R >>", "<< /Names [(B) [3 0 R /Fit] (A) [3 0 R /Fit]] >>");
        Assert.True(index.NamesComplete); Assert.Equal("Alpha", Assert.Single(index.Names));
        Assert.False(index.ByteStringsComplete); Assert.Empty(index.ByteStrings);
    }

    [Fact]
    public void OriginalDictionaryOutsideBoundedWindowDoesNotAuthorizeCompleteIndex()
    {
        var index = Inspect(Build("/Dests 7 0 R", "<< /" + new string('a', 4096) + " [3 0 R /Fit] >>"));
        Assert.False(index.NamesComplete); Assert.Empty(index.Names);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("cancel-false")]
    [InlineData("changed")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("wrong-object")]
    public void OriginalQualificationFailuresRemainUnknownOrPropagate(string scenario)
    {
        using var stream = new MemoryStream(Build(""));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigNamedDestinationIndexReader(reference => scenario == "wrong-object"
            ? new ObjectToken(XrefLocation.File(0), new(99, 0), document.Structure.Catalog.CatalogDictionary)
            : document.Structure.GetObject(reference), (_, _) =>
            {
                if (scenario == "cancel-false") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("named-index-fixture");
                if (scenario == "io") throw new IOException("Original index unavailable.");
                if (scenario == "limit") throw new PdfInspectionLimitException("Original index budget.");
                return false;
            }, new(), cancellation.Token);
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "cancel-false") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary));
        else
        {
            var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
            Assert.False(index.NamesComplete); Assert.False(index.ByteStringsComplete);
        }
    }

    [Theory]
    [InlineData(3, true, false)]
    [InlineData(4, true, true)]
    public void AbsentContainersHaveExactSharedWorkBoundary(int work, bool names, bool strings)
    {
        using var stream = new MemoryStream(Build(""));
        using var document = PdfDocument.Open(stream);
        var reader = new PdfPigNamedDestinationIndexReader(reference => document.Structure.GetObject(reference), (_, _) => true,
            new() { MaxPdfObjects = work }, CancellationToken.None);
        var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        Assert.Equal(names, index.NamesComplete); Assert.Equal(strings, index.ByteStringsComplete);
    }

    [Theory]
    [InlineData(1, 64, 1024, false)]
    [InlineData(2, 64, 1024, true)]
    [InlineData(2, 0, 1024, false)]
    [InlineData(2, 64, 1, false)]
    public void KeysDepthAndBytesAreBoundedBeforePublishing(int keys, int depth, int bytes, bool expected)
    {
        using var stream = new MemoryStream(Build("/Names 7 0 R", "<< /Dests 8 0 R >>", "<< /Kids [9 0 R] >>",
            "<< /Limits [(A) (B)] /Names [(A) [3 0 R /Fit] (B) [3 0 R /Fit]] >>"));
        using var document = PdfDocument.Open(stream);
        var reader = new PdfPigNamedDestinationIndexReader(reference => document.Structure.GetObject(reference), (_, _) => true,
            new() { MaxPdfLinks = keys, MaxPdfDepth = depth, MaxFileBytes = bytes }, CancellationToken.None);
        var index = reader.Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        Assert.Equal(expected, index.ByteStringsComplete);
        if (!expected) Assert.Empty(index.ByteStrings);
    }

    [Fact]
    public void IndexCollectionsAreDefensivelyCopied()
    {
        var names = new[] { "Alpha" }; var strings = new[] { "41" };
        var index = new PdfNamedDestinationIndex(true, names, true, strings, names, strings);
        names[0] = "Changed"; strings[0] = "42";
        Assert.Equal("Alpha", Assert.Single(index.Names)); Assert.Equal("41", Assert.Single(index.ByteStrings));
        Assert.Equal("Alpha", Assert.Single(index.MissingPageNames)); Assert.Equal("41", Assert.Single(index.MissingPageByteStrings));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)index.Names)[0] = "Changed");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)index.MissingPageNames)[0] = "Changed");
    }

    private static PdfNamedDestinationIndex Inspect(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return Assert.IsType<PdfNamedDestinationIndex>(new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None).NamedDestinationIndex);
    }

    private static PdfNamedDestinationIndex InspectOriginal(string catalog, params string[] dictionaries)
        => InspectOriginalWithPages(null, catalog, dictionaries);

    private static PdfNamedDestinationIndex InspectOriginalWithPages(Func<IndirectReference, bool?>? containsPage,
        string catalog, params string[] dictionaries)
    {
        var source = System.Text.Encoding.ASCII.GetString(Build(catalog, dictionaries));
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(source));
        var objects = new Dictionary<IndirectReference, ObjectToken>();
        Add(1, "<< /Type /Catalog /Pages 2 0 R " + catalog + " >>");
        for (var index = 0; index < dictionaries.Length; index++) Add(index + 7, dictionaries[index]);
        var original = new PdfPigNullActivationReader(stream, new(), () => { }, CancellationToken.None);
        var reader = new PdfPigNamedDestinationIndexReader(reference => objects.GetValueOrDefault(reference),
            (reference, expected) => original.CheckDictionary(reference, objects.GetValueOrDefault(reference), expected),
            new(), CancellationToken.None, containsPage);
        return reader.Read(new(1, 0), Assert.IsType<DictionaryToken>(objects[new(1, 0)].Data));

        void Add(int number, string raw)
        {
            var scanner = new CoreTokenScanner(new MemoryInputBytes(System.Text.Encoding.ASCII.GetBytes(raw)),
                new StackDepthGuard(64), useLenientParsing: false);
            Assert.True(scanner.MoveNext());
            var dictionary = Assert.IsType<DictionaryToken>(scanner.CurrentToken);
            var offset = source.IndexOf(number.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 0 obj\n", StringComparison.Ordinal);
            Assert.True(offset >= 0);
            var reference = new IndirectReference(number, 0);
            objects.Add(reference, new(XrefLocation.File(offset), reference, dictionary));
        }
    }

    internal static byte[] Build(string catalog, params string[] objects) =>
        PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", catalog, objects);
}
