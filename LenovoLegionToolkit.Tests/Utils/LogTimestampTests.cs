using System;
using System.Globalization;
using System.Threading;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.Utils;

/// <summary>Log lines start with the same timestamp format whatever culture the writing thread has.</summary>
public class LogTimestampTests
{
    [Theory]
    [InlineData("en-IN")]   // wrote 24-11-2026 before
    [InlineData("de-DE")]   // wrote 24.11.2026
    [InlineData("en-US")]
    [InlineData("")]        // invariant
    public void Timestamp_IsTheSameInEveryCulture(string culture)
    {
        var before = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
            Assert.Equal("24/11/2026 18:02:24.583", Log.FormatTimestamp(new DateTime(2026, 11, 24, 18, 2, 24, 583)));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = before;
        }
    }
}
