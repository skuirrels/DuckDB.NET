# Skuirrels DuckDB.NET fork

This is an unofficial stable build from the
[`skuirrels/DuckDB.NET`](https://github.com/skuirrels/DuckDB.NET) fork. It
packages the consolidated performance work for DuckDB v1.5.6 under distinct
`Skuirrels.DuckDB.NET.*` package IDs.

Install the bundled provider explicitly:

```shell
dotnet add package Skuirrels.DuckDB.NET.Data.Full --version 1.5.8
```

NuGet packages:

- [`Skuirrels.DuckDB.NET.Data.Full`](https://www.nuget.org/packages/Skuirrels.DuckDB.NET.Data.Full/)
- [`Skuirrels.DuckDB.NET.Bindings.Full`](https://www.nuget.org/packages/Skuirrels.DuckDB.NET.Bindings.Full/)

The package keeps the official `DuckDB.NET.Data` namespaces and assembly names,
so application source code does not need to change. Do not reference this fork
package and the official `DuckDB.NET.Data.Full` package in the same dependency
graph because they contain assemblies with the same identities.

This release bundles DuckDB v1.5.6 and includes the consolidated appender,
parameter binding, prepared-command, result materialisation, and scoped-writer
optimisations from the fork. Version 1.5.7 adds MAP writes through the appender
and parameter binding, and stops numeric appends from corrupting columns of a
different width.

Version 1.5.8 makes reading a `DECIMAL` of more than 18 digits, such as
`DECIMAL(28,12)` or `DECIMAL(38,x)`, seven to twenty times faster with no
allocation per value. Such a value now keeps the scale of its column, as a
`DECIMAL` of 18 digits or fewer already did: `1.5` in a `DECIMAL(28,12)` column
reads as `1.500000000000` rather than `1.5`. The values are numerically equal,
but the text from `ToString()` now shows the trailing zeros. This applies when
the digits fit the 96 bits of `System.Decimal` and the column's scale is 28 or
less; a larger value, or a column with a scale above 28, is still rounded to
what `System.Decimal` can hold, as before. A decimal that was read this way and
is then bound as a parameter carries the column's scale, so its inferred
`DECIMAL` type is wider than it was (`DECIMAL(13,12)` rather than `DECIMAL(2,1)`
for that `1.5`). A value beyond the range of `System.Decimal` still throws
`OverflowException`, now with a message that names the column.

When equivalent upstream changes are released, move back to the official
`DuckDB.NET.Data.Full` package.

The original DuckDB.NET and DuckDB licences and attribution are included in the
package.

Report fork-specific problems in the
[`skuirrels/DuckDB.NET` issue tracker](https://github.com/skuirrels/DuckDB.NET/issues/new).
