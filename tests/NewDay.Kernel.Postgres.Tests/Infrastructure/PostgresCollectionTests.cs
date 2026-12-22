namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #782: the PostgreSQL collection runs about 1,700 tests one class at a time. Its fixture is a class fixture declared on
/// the collection, so each class's databases are dropped when that class ends; one fixture for the whole collection would
/// keep every database, and their statistics, until the last class (#780).
/// </summary>
public sealed class PostgresCollectionTests
{
    [Fact]
    public void Each_class_of_the_PostgreSQL_collection_gets_a_fixture_of_its_own()
    {
        var fixtures = typeof(PostgresCollectionDefinition).GetInterfaces();

        Assert.Contains(typeof(IClassFixture<PostgresServer>), fixtures);
        Assert.DoesNotContain(typeof(ICollectionFixture<PostgresServer>), fixtures);
    }
}
