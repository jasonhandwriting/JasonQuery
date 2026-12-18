using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S2b1: intentional contract change; no forms or database connections are constructed.
    [TestClass]
    [TestCategory("LRS2b1")]
    public sealed class SchemaBrowserOpeningGoldenTests
    {
        private const SharedSchemaExplorerMenuCommand Open = SharedSchemaExplorerMenuCommand.OpenSchemaBrowser;

        private static SchemaExplorerSelectionInfo Selection(DataSourceType sourceType, string schemaType = "Tables")
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = sourceType,
                SchemaType = schemaType,
                SchemaName = "orders",
                SchemaNode = sourceType == DataSourceType.Oracle ? string.Empty : "sampledb",
                SchemaDbo = "dbo",
                ObjectId = "1234",
                OracleSelectedOwner = "JQ98XX",
                HasQualifiedOracleSelectedOwner = true
            };
        }

        [TestMethod]
        [DataRow(DataSourceType.Oracle, "Tables")]
        [DataRow(DataSourceType.Oracle, "Views")]
        [DataRow(DataSourceType.PostgreSql, "Tables")]
        [DataRow(DataSourceType.PostgreSql, "Views")]
        [DataRow(DataSourceType.SqlServer, "Tables")]
        [DataRow(DataSourceType.SqlServer, "Views")]
        [DataRow(DataSourceType.MySql, "Tables")]
        [DataRow(DataSourceType.MySql, "Views")]
        public void B01_BrowserHostOffersAndAllowsOpenForQualifiedObject(DataSourceType sourceType, string schemaType)
        {
            var selection = Selection(sourceType, schemaType);
            var target = LeftPanelTargetKind.SchemaBrowserForm;
            var menu = SharedSchemaExplorerContextMenuPolicy.Plan(target, selection).ToArray();

            Assert.AreEqual(1, menu.Count(command => command == Open));
            Assert.AreEqual(1, menu.Count(command => command == SharedSchemaExplorerMenuCommand.ShowDdl));

            Assert.AreEqual(SharedSchemaExplorerMenuCommand.ShowDdl, menu[0], "ShowDdl must be the first object command.");
            Assert.AreEqual(Open, menu[1], "Keep the Browser entry after ShowDdl.");
            Assert.AreEqual(SharedSchemaExplorerMenuCommand.GenerateSqlStatement, menu[2], "Keep the generator after the Browser entry.");

            Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, Open));
            Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction(target, selection, Open, true));
            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction(target, selection, Open, false));
        }

        [TestMethod]
        public void B02_UnreadableSnapshotCannotOfferOpen()
        {
            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction
            (
                LeftPanelTargetKind.QueryForm, Selection(DataSourceType.PostgreSql), Open, false
            ));

            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction
            (
                LeftPanelTargetKind.SchemaBrowserForm, Selection(DataSourceType.PostgreSql), Open, false
            ));
        }

        [TestMethod]
        public void B03_NullInvalidAndColumnSelectionsCannotOpen()
        {
            var invalid = Selection(DataSourceType.PostgreSql);

            invalid.Kind = SchemaExplorerSelectionKind.Invalid;

            var column = Selection(DataSourceType.PostgreSql);

            column.Kind = SchemaExplorerSelectionKind.ColumnInfo;
            column.IsColumnInfoRow = true;

            foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
            {
                foreach (var selection in new[] { null, invalid, column })
                {
                    CollectionAssert.DoesNotContain(SharedSchemaExplorerContextMenuPolicy.Plan(target, selection).ToArray(), Open);

                    Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, Open));
                }
            }
        }

        [TestMethod]
        public void B04_FunctionAndMissingObjectNameCannotOpen()
        {
            var function = Selection(DataSourceType.PostgreSql, "Functions");
            var missing = Selection(DataSourceType.PostgreSql);

            missing.SchemaName = string.Empty;

            foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
            {
                foreach (var selection in new[] { function, missing })
                {
                    CollectionAssert.DoesNotContain(SharedSchemaExplorerContextMenuPolicy.Plan(target, selection).ToArray(), Open);

                    Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, Open));
                }
            }
        }

        [TestMethod]
        public void B05_MissingRequiredScopeCannotExecute()
        {
            var pg = Selection(DataSourceType.PostgreSql);

            pg.SchemaNode = string.Empty;

            var mysql = Selection(DataSourceType.MySql);

            mysql.SchemaNode = string.Empty;

            var sql = Selection(DataSourceType.SqlServer);

            sql.SchemaDbo = string.Empty;

            foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
            {
                foreach (var selection in new[] { pg, mysql, sql })
                {
                    Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, Open));
                }
            }
        }

        [TestMethod]
        public void B06_NoneHostAndUnsupportedProviderCannotOpen()
        {
            var unsupported = Selection(DataSourceType.None);
            var valid = Selection(DataSourceType.PostgreSql);

            CollectionAssert.DoesNotContain(SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.None, valid).ToArray(), Open);

            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.None, valid, Open));

            CollectionAssert.DoesNotContain(SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.SchemaBrowserForm, unsupported).ToArray(), Open);

            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.SchemaBrowserForm, unsupported, Open));
        }

        [TestMethod]
        public void B07_QueryHostStillAllowsOpen()
        {
            foreach (var sourceType in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var schemaType in new[] { "Tables", "Views" })
                {
                    var selection = Selection(sourceType, schemaType);

                    CollectionAssert.Contains(SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.QueryForm, selection).ToArray(), Open);

                    Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selection, Open));
                }
            }
        }

        [TestMethod]
        public void B08_F7OpeningMustLeaveLegacyModalEntry()
        {
            var source = FormSource("MainForm.SharedSchemaExplorerObjectCommands.cs");

            Assert.IsFalse(Regex.IsMatch(source, @"\bMyGlobal\s*\.\s*DisplaySchemaBrowser\s*\("), "F7 must not call the legacy Modal Dialog entry.");
            Assert.IsTrue(Regex.IsMatch(source, @"\bTryOpenSchemaBrowserTab\s*\("), "F7 must call the unified MDI opening entry.");
        }

        [TestMethod]
        public void B09_EditorOpeningMustLeaveLegacyModalEntry()
        {
            var source = FormSource("QueryForm.QueryEditorContextMenu.cs");

            Assert.IsFalse(Regex.IsMatch(source, @"\bMyGlobal\s*\.\s*DisplaySchemaBrowser\s*\("), "Editor Table/View must not call the legacy Modal Dialog entry.");
            Assert.IsTrue(Regex.IsMatch(source, @"\bTryOpenSchemaBrowserTab\s*\("), "Editor Table/View must route to the unified MDI opening entry.");
        }

        [TestMethod]
        public void B10_MainFormOwnsStronglyTypedOpeningEntry()
        {
            var mainForm = typeof(SharedSchemaExplorerObjectCommandPolicy).Assembly.GetType("JasonQuery.UI.Forms.MainForm", true);
            var methods = mainForm.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Assert.IsTrue
            (
                methods.Any
                (
                    method => method.Name == "TryOpenSchemaBrowserTab"
                    && method.ReturnType == typeof(bool)
                    && (method.IsAssembly || method.IsPublic || method.IsFamilyOrAssembly)
                    && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(SchemaExplorerSelectionInfo))
                ),
                "MainForm must expose one strongly typed MDI opening entry accessible to QueryForm."
            );
        }

        private static string FormSource(string filename)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", filename);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + filename);
            return string.Empty;
        }
    }
}
