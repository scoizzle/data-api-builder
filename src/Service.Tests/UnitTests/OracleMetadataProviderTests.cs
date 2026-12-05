// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.DataApiBuilder.Config.DatabasePrimitives;
using Azure.DataApiBuilder.Config.ObjectModel;
using Azure.DataApiBuilder.Core.Configurations;
using Azure.DataApiBuilder.Core.Models;
using Azure.DataApiBuilder.Core.Resolvers;
using Azure.DataApiBuilder.Core.Resolvers.Factories;
using Azure.DataApiBuilder.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Oracle.ManagedDataAccess.Client;

namespace Azure.DataApiBuilder.Service.Tests.UnitTests
{
    /// <summary>
    /// Unit tests for the Oracle metadata provider's provider-local overrides. Autoentity
    /// generation and linking-object generation are implemented in OracleMetadataProvider so the
    /// shared base keeps its hook-only contract.
    /// </summary>
    [TestClass]
    public class OracleMetadataProviderTests
    {
        [TestMethod]
        public async Task GenerateAutoentitiesIntoEntities_CreatesEntitiesFromOracleQueryResult()
        {
            Autoentity autoentity = new(null, null, null);
            (OracleMetadataProvider provider, RuntimeConfigProvider configProvider) =
                CreateProvider(autoentity);
            ConfigureAutoentityQuery(provider, new JsonArray(new JsonObject
            {
                ["entity_name"] = "DAB Test",
                ["object"] = "BOOKS",
                ["schema"] = "SYSTEM"
            }));

            MethodInfo method = typeof(OracleMetadataProvider).GetMethod(
                "GenerateAutoentitiesIntoEntities",
                BindingFlags.Instance | BindingFlags.NonPublic,
                new[] { typeof(IReadOnlyDictionary<string, Autoentity>) })!;
            await (Task)method.Invoke(provider, new object?[]
            {
                new Dictionary<string, Autoentity> { ["all"] = autoentity }
            })!;

            // "DAB Test" normalizes to "DABTest" and counts as one resolved entity.
            RuntimeConfig config = configProvider.GetConfig();
            Assert.AreEqual(1, config.AutoentityResolutionCounts["all"]);
            Assert.IsTrue(config.Entities.ContainsKey("DABTest"));
            Assert.AreEqual("SYSTEM.BOOKS", config.Entities["DABTest"].Source.Object);
        }

        [TestMethod]
        public async Task GenerateAutoentitiesIntoEntities_QuotesMixedCaseCatalogNames()
        {
            Autoentity autoentity = new(null, null, null);
            (OracleMetadataProvider provider, RuntimeConfigProvider configProvider) =
                CreateProvider(autoentity);
            ConfigureAutoentityQuery(provider, new JsonArray(new JsonObject
            {
                ["entity_name"] = "Customers",
                ["object"] = "Customers",
                ["schema"] = "HR"
            }));

            MethodInfo method = typeof(OracleMetadataProvider).GetMethod(
                "GenerateAutoentitiesIntoEntities",
                BindingFlags.Instance | BindingFlags.NonPublic,
                new[] { typeof(IReadOnlyDictionary<string, Autoentity>) })!;
            await (Task)method.Invoke(provider, new object?[]
            {
                new Dictionary<string, Autoentity> { ["all"] = autoentity }
            })!;

            Assert.AreEqual("HR.\"Customers\"", configProvider.GetConfig().Entities["Customers"].Source.Object);
        }

        [TestMethod]
        public void PopulateMetadataForLinkingObject_MultipleCreateDisabledReturnsWithoutChanges()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null);
            Dictionary<string, DatabaseObject> sourceObjects = new();

            MethodInfo method = typeof(OracleMetadataProvider).GetMethod(
                "PopulateMetadataForLinkingObject",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            method.Invoke(provider, new object[]
            {
                "Book", "Author", "dbo.book_authors", sourceObjects
            });

            Assert.AreEqual(0, provider.GetLinkingEntities().Count);
            Assert.AreEqual(0, sourceObjects.Count);
        }

        [TestMethod]
        public void PopulateColumnDefinitionWithHasDefaultAndDbType_MarksVirtualColumnsReadOnly()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null);
            SourceDefinition sourceDefinition = new();
            sourceDefinition.Columns["COMPUTED"] = new ColumnDefinition { SystemType = typeof(string) };
            sourceDefinition.Columns["PLAIN"] = new ColumnDefinition { SystemType = typeof(string) };

            System.Data.DataTable columns = new();
            columns.Columns.Add("COLUMN_NAME", typeof(string));
            columns.Columns.Add("DATA_TYPE", typeof(string));
            columns.Columns.Add("DATA_DEFAULT", typeof(string));
            columns.Columns.Add("DATA_LENGTH", typeof(object));
            columns.Columns.Add("CHAR_LENGTH", typeof(object));
            columns.Columns.Add("VIRTUAL_COLUMN", typeof(string));

            System.Data.DataRow computed = columns.NewRow();
            computed["COLUMN_NAME"] = "COMPUTED";
            computed["DATA_TYPE"] = "VARCHAR2";
            computed["DATA_DEFAULT"] = DBNull.Value;
            computed["DATA_LENGTH"] = 100;
            computed["CHAR_LENGTH"] = 100;
            computed["VIRTUAL_COLUMN"] = "YES";
            columns.Rows.Add(computed);

            System.Data.DataRow plain = columns.NewRow();
            plain["COLUMN_NAME"] = "PLAIN";
            plain["DATA_TYPE"] = "VARCHAR2";
            plain["DATA_DEFAULT"] = DBNull.Value;
            plain["DATA_LENGTH"] = 100;
            plain["CHAR_LENGTH"] = 100;
            plain["VIRTUAL_COLUMN"] = "NO";
            columns.Rows.Add(plain);

            MethodInfo method = typeof(OracleMetadataProvider).GetMethod(
                "PopulateColumnDefinitionWithHasDefaultAndDbType",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            method.Invoke(provider, new object[] { sourceDefinition, columns });

            Assert.IsTrue(sourceDefinition.Columns["COMPUTED"].IsReadOnly);
            Assert.IsFalse(sourceDefinition.Columns["PLAIN"].IsReadOnly);
        }

        [TestMethod]
        public void CreateMetadataCommand_UsesConfiguredCommandTimeout()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null, commandTimeout: 7);
            using OracleConnection connection = new();
            using OracleCommand command = provider.CreateMetadataCommand(connection, "SELECT 1 FROM DUAL");

            Assert.AreEqual(7, command.CommandTimeout);
            Assert.IsTrue(command.BindByName);
            Assert.AreEqual("SELECT 1 FROM DUAL", command.CommandText);
        }

        [TestMethod]
        public void CreateMetadataCommand_DefaultsTimeoutWhenOptionIsAbsent()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null);
            using OracleConnection connection = new();
            using OracleCommand command = provider.CreateMetadataCommand(connection, "SELECT 1 FROM DUAL");

            Assert.AreEqual(OracleOptions.DEFAULT_COMMAND_TIMEOUT_SECONDS, command.CommandTimeout);
            Assert.IsTrue(command.BindByName);
        }

        [TestMethod]
        public void CreateMetadataCommand_HonorsZeroTimeout()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null, commandTimeout: 0);
            using OracleConnection connection = new();
            using OracleCommand command = provider.CreateMetadataCommand(connection, "SELECT 1 FROM DUAL");

            Assert.AreEqual(0, command.CommandTimeout);
        }

        [TestMethod]
        public void CreateMetadataCommand_UnknownDataSourceFallsBackToDefaultTimeout()
        {
            (OracleMetadataProvider provider, _) = CreateProvider(autoentity: null, commandTimeout: 7);
            SetBaseField(provider, "_dataSourceName", "missing");
            using OracleConnection connection = new();
            using OracleCommand command = provider.CreateMetadataCommand(connection, "SELECT 1 FROM DUAL");

            Assert.AreEqual(OracleOptions.DEFAULT_COMMAND_TIMEOUT_SECONDS, command.CommandTimeout);
        }

        [TestMethod]
        public async Task GetColumnsAsync_ReadsColumnCatalogOncePerResolvedOwnerAndTable()
        {
            CountingColumnCatalogProvider provider = CreateCountingColumnCatalogProvider();

            System.Data.DataTable first = await provider.GetColumnsForTest("SYSTEM", "BOOKS", CancellationToken.None);
            System.Data.DataTable second = await provider.GetColumnsForTest("SYSTEM", "BOOKS", CancellationToken.None);

            // The catalog read and the trigger/view facts derived from it run once for the
            // resolved (owner, table); the second entity reuses the cached rows.
            Assert.AreEqual(1, provider.ColumnCatalogReads);

            // Each caller gets its own table so it can populate its own SourceDefinition.
            Assert.AreNotSame(first, second);
            Assert.AreEqual(first.Columns.Count, second.Columns.Count);
            Assert.AreEqual(first.Rows.Count, second.Rows.Count);
            for (int row = 0; row < first.Rows.Count; row++)
            {
                for (int column = 0; column < first.Columns.Count; column++)
                {
                    Assert.AreEqual(
                        first.Rows[row][column],
                        second.Rows[row][column],
                        $"value differs at row {row}, column {first.Columns[column].ColumnName}");
                }
            }
        }

        [TestMethod]
        public async Task GetColumnsAsync_ResetCatalogCachesReloadsColumnCatalog()
        {
            CountingColumnCatalogProvider provider = CreateCountingColumnCatalogProvider();
            await provider.GetColumnsForTest("SYSTEM", "BOOKS", CancellationToken.None);
            await provider.GetColumnsForTest("SYSTEM", "BOOKS", CancellationToken.None);
            Assert.AreEqual(1, provider.ColumnCatalogReads);

            typeof(OracleMetadataProvider)
                .GetMethod("ResetCatalogCaches", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(provider, null);

            await provider.GetColumnsForTest("SYSTEM", "BOOKS", CancellationToken.None);
            Assert.AreEqual(2, provider.ColumnCatalogReads);
        }

        /// <summary>
        /// Exercises the cache without a database: overrides the column-catalog read and counts
        /// it, so a cache hit is observable as a read that does not happen.
        /// </summary>
        private sealed class CountingColumnCatalogProvider : OracleMetadataProvider
        {
            public CountingColumnCatalogProvider(
                RuntimeConfigProvider runtimeConfigProvider,
                RuntimeConfigValidator runtimeConfigValidator,
                IAbstractQueryManagerFactory queryManagerFactory,
                ILogger<ISqlMetadataProvider> logger,
                string dataSourceName)
                : base(runtimeConfigProvider, runtimeConfigValidator, queryManagerFactory, logger, dataSourceName)
            {
            }

            public int ColumnCatalogReads { get; private set; }

            public Task<System.Data.DataTable> GetColumnsForTest(
                string schemaName,
                string tableName,
                CancellationToken cancellationToken) =>
                GetColumnsAsync(schemaName, tableName, cancellationToken);

            protected override Task<System.Data.DataTable> ReadColumnCatalogAsync(
                string owner,
                string table,
                CancellationToken cancellationToken)
            {
                ColumnCatalogReads++;
                System.Data.DataTable columns = new();
                columns.Columns.Add("COLUMN_NAME", typeof(string));
                columns.Columns.Add("DATA_TYPE", typeof(string));
                columns.Columns.Add("DATA_DEFAULT", typeof(string));
                columns.Columns.Add("DATA_PRECISION", typeof(object));
                columns.Columns.Add("DATA_SCALE", typeof(object));
                columns.Columns.Add("DATA_LENGTH", typeof(object));
                columns.Columns.Add("CHAR_LENGTH", typeof(object));
                columns.Columns.Add("VIRTUAL_COLUMN", typeof(string));

                System.Data.DataRow row = columns.NewRow();
                row["COLUMN_NAME"] = "ID";
                row["DATA_TYPE"] = "NUMBER";
                row["DATA_DEFAULT"] = DBNull.Value;
                row["DATA_PRECISION"] = 10;
                row["DATA_SCALE"] = 0;
                row["DATA_LENGTH"] = 22;
                row["CHAR_LENGTH"] = DBNull.Value;
                row["VIRTUAL_COLUMN"] = "NO";
                columns.Rows.Add(row);
                return Task.FromResult(columns);
            }
        }

        private static CountingColumnCatalogProvider CreateCountingColumnCatalogProvider()
        {
            RuntimeConfig runtimeConfig = new(
                Schema: string.Empty,
                DataSource: new DataSource(
                    DatabaseType.Oracle,
                    "User Id=system;Password=x;Data Source=localhost:1521/x",
                    Options: null),
                Entities: new RuntimeEntities(new Dictionary<string, Entity>()));
            RuntimeConfigProvider configProvider = TestHelper.GenerateInMemoryRuntimeConfigProvider(runtimeConfig);

            Mock<IAbstractQueryManagerFactory> factory = new();
            factory.Setup(x => x.GetQueryBuilder(DatabaseType.Oracle)).Returns(Mock.Of<IQueryBuilder>());
            factory.Setup(x => x.GetQueryExecutor(DatabaseType.Oracle)).Returns(Mock.Of<IQueryExecutor>());

            return new CountingColumnCatalogProvider(
                configProvider,
                runtimeConfigValidator: null!,
                factory.Object,
                NullLogger<ISqlMetadataProvider>.Instance,
                configProvider.GetConfig().DefaultDataSourceName);
        }

        private static (OracleMetadataProvider Provider, RuntimeConfigProvider ConfigProvider) CreateProvider(
            Autoentity? autoentity,
            int? commandTimeout = null)
        {
            OracleMetadataProvider provider = (OracleMetadataProvider)RuntimeHelpers.GetUninitializedObject(
                typeof(OracleMetadataProvider));

            SetBaseField(provider, "_databaseType", DatabaseType.Oracle);
            SetBaseField(provider, "_linkingEntities", new Dictionary<string, Entity>());
            SetBaseField(provider, "_logger", NullLogger<ISqlMetadataProvider>.Instance);
            SetBaseAutoProperty(provider, "EntityBackingColumnsToExposedNames", new Dictionary<string, Dictionary<string, string>>());
            SetBaseAutoProperty(provider, "EntityExposedNamesToBackingColumnNames", new Dictionary<string, Dictionary<string, string>>());

            Dictionary<string, object?>? options = commandTimeout is null
                ? null
                : new Dictionary<string, object?> { ["command-timeout"] = commandTimeout.Value };
            RuntimeConfig runtimeConfig = new(
                Schema: string.Empty,
                DataSource: new DataSource(
                    DatabaseType.Oracle,
                    "User Id=system;Password=x;Data Source=localhost:1521/x",
                    Options: options),
                Entities: new RuntimeEntities(new Dictionary<string, Entity>()))
            {
                Autoentities = autoentity is null
                    ? new RuntimeAutoentities(new Dictionary<string, Autoentity>())
                    : new RuntimeAutoentities(new Dictionary<string, Autoentity> { ["all"] = autoentity })
            };
            RuntimeConfigProvider configProvider = TestHelper.GenerateInMemoryRuntimeConfigProvider(runtimeConfig);

            SetBaseField(provider, "_runtimeConfigProvider", configProvider);
            typeof(OracleMetadataProvider)
                .GetField("_runtimeConfigProvider", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(provider, configProvider);
            SetBaseField(provider, "_dataSourceName", configProvider.GetConfig().DefaultDataSourceName);
            return (provider, configProvider);
        }

        private static void ConfigureAutoentityQuery(OracleMetadataProvider provider, JsonArray result)
        {
            Mock<IQueryExecutor> queryExecutor = new();
            queryExecutor.Setup(x => x.ExecuteQueryAsync(
                    It.IsAny<string>(),
                    It.IsAny<IDictionary<string, DbConnectionParam>>(),
                    It.IsAny<Func<System.Data.Common.DbDataReader, List<string>?, Task<JsonArray>>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(),
                    It.IsAny<List<string>>()))
                .ReturnsAsync(result);
            Mock<IQueryBuilder> queryBuilder = new();
            queryBuilder.Setup(x => x.BuildGetAutoentitiesQuery()).Returns("SELECT autoentities FROM dual");
            SetBaseAutoProperty(provider, "QueryExecutor", queryExecutor.Object);
            SetBaseAutoProperty(provider, "SqlQueryBuilder", queryBuilder.Object);
        }

        private static void SetBaseField(OracleMetadataProvider provider, string fieldName, object value) =>
            typeof(OracleMetadataProvider).BaseType!.GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(provider, value);

        private static void SetBaseAutoProperty(OracleMetadataProvider provider, string propertyName, object value) =>
            typeof(OracleMetadataProvider).BaseType!.GetField($"<{propertyName}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(provider, value);
    }
}
