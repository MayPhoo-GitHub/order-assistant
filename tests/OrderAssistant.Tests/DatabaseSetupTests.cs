using OrderAssistant.Api.Data.Postgres;

namespace OrderAssistant.Tests;

public class DatabaseSetupTests
{
    [Theory]
    [InlineData("postgresql://demo:p%40ss@db.internal:6543/orders_db", "Host=db.internal;Port=6543;Database=orders_db;Username=demo;Password=p@ss")]
    [InlineData("postgres://demo:secret@dpg-abc-a/orders", "Host=dpg-abc-a;Port=5432;Database=orders;Username=demo;Password=secret")]
    [InlineData("Host=localhost;Database=orders", "Host=localhost;Database=orders")]
    public void FromUrl_ConvertsUrlsAndKeepsKeyValueStrings(string input, string expected) =>
        Assert.Equal(expected, DatabaseSetup.FromUrl(input));
}
