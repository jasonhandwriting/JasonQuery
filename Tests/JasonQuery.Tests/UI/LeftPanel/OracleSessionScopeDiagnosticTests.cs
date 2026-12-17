using JasonQuery.Database.Providers.Readers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Reflection;

namespace JasonQuery.Tests.UI.LeftPanel
{
    [TestClass]
    [TestCategory("F7L2B2BDIAG")]
    public sealed class OracleSessionScopeDiagnosticTests
    {
        //Exercise the existing private formatter without opening a database connection.
        private static string Format(string code, string detail)
        {
            var method = typeof(OracleReader).GetMethod
            (
                "BuildSessionScopeDiagnosticErrorMessage",
                BindingFlags.Static | BindingFlags.NonPublic
            );

            Assert.IsNotNull(method, "OracleReader must retain the shared diagnostic formatter.");
            Assert.AreEqual(typeof(string), method.ReturnType);
            Assert.IsTrue(method.IsPrivate);
            Assert.IsTrue(method.IsStatic);

            return (string)method.Invoke(null, new object[] { code, detail });
        }

        private static string ScopeSql()
        {
            var field = typeof(OracleReader).GetField
            (
                "SessionScopeSql",
                BindingFlags.Static | BindingFlags.NonPublic
            );

            Assert.IsNotNull(field, "Diagnostic SQL must refer to the Reader's actual verification SQL.");
            Assert.IsTrue(field.IsLiteral);

            return (string)field.GetRawConstantValue();
        }

        [TestMethod]
        public void D01_NoRowsErrorRetainsCodeAndSpecificReason()
        {
            var message = Format("JQ-ORA-SCOPE-001", "The identity query returned no rows.");

            Assert.Contains("JQ-ORA-SCOPE-001", message);
            Assert.Contains("The identity query returned no rows.", message);
        }

        [TestMethod]
        public void D02_MissingValueErrorRetainsCodeAndExactMissingField()
        {
            var message = Format("JQ-ORA-SCOPE-002", "Missing value(s): CON_NAME.");

            Assert.Contains("JQ-ORA-SCOPE-002", message);
            Assert.Contains("Missing value(s): CON_NAME.", message);
        }

        [TestMethod]
        public void D03_DiagnosticSqlMatchesActualReaderVerificationSql()
        {
            var sql = ScopeSql();
            var message = Format("JQ-ORA-SCOPE-001", "No rows.");

            Assert.Contains(sql + ";", message);
            Assert.AreEqual(1, message.Split(new[] { sql + ";" }, StringSplitOptions.None).Length - 1);
        }

        [TestMethod]
        public void D04_BothErrorCodesShareTheSameDiagnosticSql()
        {
            var sql = ScopeSql() + ";";
            var noRows = Format("JQ-ORA-SCOPE-001", "No rows.");
            var missing = Format("JQ-ORA-SCOPE-002", "Missing value(s): SESSION_USER, DB_NAME, CON_NAME.");

            Assert.Contains(sql, noRows);
            Assert.Contains(sql, missing);
            Assert.AreEqual(1, missing.Split(new[] { sql }, StringSplitOptions.None).Length - 1);
        }

        [TestMethod]
        public void D05_ActualDiagnosticQueryIsReadOnlySessionScopeSelect()
        {
            var sql = ScopeSql().Trim();

            Assert.IsTrue(sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("SYS_CONTEXT('USERENV','SESSION_USER')", sql);
            Assert.Contains("SYS_CONTEXT('USERENV','DB_NAME')", sql);
            Assert.Contains("SYS_CONTEXT('USERENV','CON_NAME')", sql);
            Assert.IsTrue(sql.EndsWith(" FROM DUAL", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(sql.Contains(";"), "The verification command must be a single SELECT statement.");
        }

        [TestMethod]
        public void D06_BothErrorsExplainConnectionWasRejectedForSafety()
        {
            foreach (var code in new[] { "JQ-ORA-SCOPE-001", "JQ-ORA-SCOPE-002" })
            {
                Assert.Contains("rejected this connection for safety", Format(code, "Diagnostic failure."));
            }
        }

        [TestMethod]
        public void D07_ExternalTroubleshootingToolsAreNamed()
        {
            var message = Format("JQ-ORA-SCOPE-001", "No rows.");

            Assert.Contains("SQL Developer", message);
            Assert.Contains("SQL*Plus", message);
            Assert.Contains("same Oracle account and connection settings", message);
        }

        [TestMethod]
        public void D08_ExternalSessionIsNotMisrepresentedAsOriginalSession()
        {
            var message = Format("JQ-ORA-SCOPE-002", "Missing value(s): DB_NAME.");

            Assert.Contains("separate session", message);
            Assert.Contains("cannot verify the identity of the rejected JasonQuery session", message);
        }

        [TestMethod]
        public void D09_MessageExplainsWhatToShareWithDba()
        {
            var message = Format("JQ-ORA-SCOPE-001", "No rows.");

            Assert.Contains("error code", message);
            Assert.Contains("SQL result", message);
            Assert.Contains("DBA", message);
        }

        [TestMethod]
        public void D10_MultipleMissingFieldNamesArePreservedWithoutGuessing()
        {
            const string detail = "Missing value(s): SESSION_USER, DB_NAME, CON_NAME.";
            var message = Format("JQ-ORA-SCOPE-002", detail);

            Assert.Contains(detail, message);
            Assert.IsFalse(message.Contains("password"));
        }
    }
}
