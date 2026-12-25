using System;
using System.IO;
using System.Security.Cryptography;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;

namespace UNCAD.CadIntegration
{
    /// <summary>验证实际加载的插件来自本次测试的隔离目录，且内容与解压包一致。</summary>
    public sealed class PackageSelfTestCommand
    {
        [CommandMethod("UNCAD_PACKAGE_SELFTEST")]
        public void Verify()
        {
            var result = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(result)) return;
            try
            {
                var path = typeof(CadContext).Assembly.Location;
                var expected = Path.Combine(Environment.GetEnvironmentVariable("UNCAD_CAD_BIN"), "UNCAD.dll");
                if (!StringComparer.OrdinalIgnoreCase.Equals(path, expected))
                    throw new InvalidOperationException("Unexpected plugin location: " + path);
                using (var input = File.OpenRead(path))
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                    if (hash != Environment.GetEnvironmentVariable("UNCAD_CAD_PACKAGE_HASH"))
                        throw new InvalidOperationException("AutoCAD loaded a different version of UNCAD.dll.");
                }
                File.WriteAllText(result, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(result, ex.ToString()); }
        }
    }
}
