using System;
using System.IO;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class ResultOutputActionsTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ExistingOutput_LaunchesOnlyItsDirectory(bool containingFile)
        {
            string directory = Path.Combine(Path.GetTempPath(), "UNCAD 结果 " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string file = Path.Combine(directory, "成果.pdf");
                File.WriteAllText(file, "test");
                string launched = null;
                int calls = 0;
                string error = ResultOutputActions.TryOpenDirectory(
                    containingFile ? file : directory, containingFile,
                    path => { launched = path; calls++; });
                Assert.Null(error);
                Assert.Equal(directory, launched);
                Assert.Equal(1, calls);
                Assert.Equal("test", File.ReadAllText(file));
            }
            finally { Directory.Delete(directory, true); }
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("", true)]
        [InlineData("https://example.com", false)]
        [InlineData(@"C:relative", false)]
        [InlineData(@"\\.\pipe\test", false)]
        [InlineData(@"\\?\C:\test", false)]
        [InlineData(@"relative\test.pdf", true)]
        public void InvalidOrEmptyPath_DoesNotLaunch(string path, bool containingFile)
        {
            Assert.NotNull(ResultOutputActions.TryOpenDirectory(path, containingFile,
                _ => throw new InvalidOperationException("unexpected launch")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MissingOutput_DoesNotLaunchOrCreateDirectory(bool containingFile)
        {
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            int calls = 0;
            Assert.NotNull(ResultOutputActions.TryOpenDirectory(
                containingFile ? Path.Combine(missing, "gone.pdf") : missing,
                containingFile, _ => calls++));
            Assert.Equal(0, calls);
            Assert.False(Directory.Exists(missing));
        }

        [Fact]
        public void DeletedFileInExistingFolder_DoesNotLaunch()
        {
            int calls = 0;
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdf");
            Assert.Contains("成果文件", ResultOutputActions.TryOpenDirectory(missing, true, _ => calls++));
            Assert.Equal(0, calls);
        }

        [Fact]
        public void LaunchException_IsReturnedAsVisibleFailureReason()
        {
            string error = ResultOutputActions.TryOpenDirectory(Path.GetTempPath(), false,
                _ => throw new InvalidOperationException("test-shell-error"));
            Assert.Contains("test-shell-error", error);
        }
    }
}
