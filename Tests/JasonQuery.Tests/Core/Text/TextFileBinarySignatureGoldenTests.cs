using JasonQuery.Core.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text;

namespace JasonQuery.Tests.Core.Text
{
    [TestClass]
    [TestCategory("UIPERFED2F1")]
    public sealed class TextFileBinarySignatureGoldenTests
    {
        //Valid compact ZIP fixtures. The first reproduces the reported header and aligned UTF-16 LE newline trap without embedding the user's uploaded archive.
        private const string DeflatedZip = "UEsDBBQAAAAIAAAAll0OSYGCIAAAAB4AAAAKAAAAUkVBRE1FLnR4dPNKLM7PCyxNLapUiPIMUChKTS9KLS7OzM9TMDTg5QIAUEsBAhQDFAAAAAgAAACWXQ5JgYIgAAAAHgAAAAoAAAAAAAAAAAAAAIABAAAAAFJFQURNRS50eHRQSwUGAAAAAAEAAQA4AAAASAAAAAAA";
        private const string StoredZip = "UEsDBBQAAAAAAAAAll1Q8ny9CwAAAAsAAAANAAAAc2FtcGxlMTIzLnNxbFNFTEVDVCAxOw0KUEsBAhQDFAAAAAAAAACWXVDyfL0LAAAACwAAAA0AAAAAAAAAAAAAAIABAAAAAHNhbXBsZTEyMy5zcWxQSwUGAAAAAAEAAQA7AAAANgAAAAAA";
        private const string EmptyZip = "UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==";

        //Valid ZIP with the existing Office(x)-recognition flag pattern.
        //This is a header compatibility fixture, not a claim that its payload is OOXML.
        private const string LegacyOfficePattern = "UEsDBBQABgAIAAAAll0OSYGCIAAAAB4AAAAKAAAAUkVBRE1FLnR4dPNKLM7PCyxNLapUiPIMUChKTS9KLS7OzM9TMDTg5QIAUEsBAhQDFAAGAAgAAACWXQ5JgYIgAAAAHgAAAAoAAAAAAAAAAAAAAIABAAAAAFJFQURNRS50eHRQSwUGAAAAAAEAAQA4AAAASAAAAAAA";

        private static void WithTemporaryFile(byte[] bytes, string extension, Action<string> verify)
        {
            var fileName = Path.Combine
            (
                Path.GetTempPath(),
                $"JasonQuery-BinarySignature-{Guid.NewGuid():N}{extension}"
            );

            try
            {
                File.WriteAllBytes(fileName, bytes);

                verify(fileName);

                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(fileName), "Classification and loading must not change the source file.");
            }
            finally
            {
                if (File.Exists(fileName))
                {
                    File.Delete(fileName);
                }
            }
        }

        private static void AssertBinary(string encodedFixture, string extension, string expectedType)
        {
            WithTemporaryFile(Convert.FromBase64String(encodedFixture), extension, fileName =>
            {
                var endOfLineStyle = string.Empty;
                var encodingName = TextEncodingDetector.GetTextEncode(fileName, ref endOfLineStyle);

                Assert.AreEqual("Binary" + '`' + expectedType, encodingName, "A known ZIP-family signature must take precedence over text encoding heuristics.");

                var result = TextFileLoadHelper.Load(fileName, false);

                Assert.IsFalse(result.IsSuccess, "A recognized binary file must not be delivered as SQL editor text.");
                Assert.IsTrue(result.IsBinaryFile);
                Assert.AreEqual(expectedType, result.BinaryFileType);
                Assert.AreEqual(string.Empty, result.Text);
            });
        }

        private static void AssertText(byte[] bytes, string extension, string expectedEncoding, string expectedText, bool assumeBackup = false)
        {
            WithTemporaryFile(bytes, extension, fileName =>
            {
                var result = TextFileLoadHelper.Load(fileName, assumeBackup);

                Assert.IsTrue(result.IsSuccess);
                Assert.IsFalse(result.IsBinaryFile);
                Assert.AreEqual(expectedEncoding, result.EncodingName);
                Assert.AreEqual(expectedText, result.Text);
            });
        }

        private static byte[] EncodeWithPreamble(string text, Encoding encoding)
        {
            var preamble = encoding.GetPreamble();
            var content = encoding.GetBytes(text);
            var bytes = new byte[preamble.Length + content.Length];

            Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
            Buffer.BlockCopy(content, 0, bytes, preamble.Length, content.Length);

            return bytes;
        }

        [TestMethod]
        public void UIPERFED2F101_DeflatedZipWinsOverUtf16NewlineHeuristic()
        {
            AssertBinary(DeflatedZip, ".zip", "ZIP");
        }

        [TestMethod]
        public void UIPERFED2F102_StoredZipIsRejectedEvenWithSqlExtension()
        {
            AssertBinary(StoredZip, ".sql", "ZIP");
        }

        [TestMethod]
        public void UIPERFED2F103_EmptyZipEndOfCentralDirectoryIsBinary()
        {
            AssertBinary(EmptyZip, ".zip", "ZIP");
        }

        [TestMethod]
        public void UIPERFED2F104_ExistingOfficeHeaderRecognitionRetainsItsLabel()
        {
            AssertBinary(LegacyOfficePattern, ".docx", "Microsoft Office(x)");
        }

        [TestMethod]
        public void UIPERFED2F105_PlainPkAndBmTextAndShortFilesAreNotBinary()
        {
            //Use a misleading extension deliberately: content, not extension, owns classification.
            foreach (var text in new[] { "PK", "P", "PK SELECT 1;\r\n", "BM SELECT 2;\r\n" })
            {
                AssertText(Encoding.ASCII.GetBytes(text), ".zip", "ASCII", text);
            }

            AssertText(Array.Empty<byte>(), ".zip", "UTF-8", string.Empty);
        }

        [TestMethod]
        public void UIPERFED2F106_ValidUtf8AndNormalizationArePreserved()
        {
            const string source = "SELECT '測試';\n\tSELECT 2;\r";
            const string expected = "SELECT '測試';\r\n    SELECT 2;\r\n";

            AssertText(EncodeWithPreamble(source, new UTF8Encoding(true)), ".sql", "UTF-8 BOM", expected);
            AssertText(EncodeWithPreamble(source, new UTF8Encoding(false)), ".sql", "UTF-8", expected);
        }

        [TestMethod]
        public void UIPERFED2F107_ValidUtf16WithAndWithoutBomIsPreserved()
        {
            const string source = "SELECT 1;\r\nSELECT 2;\r\n";

            AssertText(EncodeWithPreamble(source, new UnicodeEncoding(false, true)), ".sql", "UTF-16 LE", source);
            AssertText(EncodeWithPreamble(source, new UnicodeEncoding(false, false)), ".sql", "UTF-16 LE", source);
            AssertText(EncodeWithPreamble(source, new UnicodeEncoding(true, true)), ".sql", "UTF-16 BE", source);
            AssertText(EncodeWithPreamble(source, new UnicodeEncoding(true, false)), ".sql", "UTF-16 BE", source);
        }

        [TestMethod]
        public void UIPERFED2F108_ExistingBackupEncodingAssumptionRemainsUnchanged()
        {
            const string source = "SELECT '備份';\r\n";

            AssertText(EncodeWithPreamble(source, new UTF8Encoding(true)), ".tmp", "UTF-8 BOM", source, assumeBackup: true);
        }
    }
}
