using San14Tenkazu.Seasons;
using San14Tenkazu.EnvironmentRules;

namespace San14Tenkazu.Tests;

public class SeasonNativeBundleTests
{
    [Theory]
    [InlineData("SeasonBridge.dll")][InlineData("build.json")][InlineData("sources/SeasonTreeColorGpu.h")]
    public void PackagedBuildRejectsChangedDllManifestAndSourceWithoutOverwriting(string file)
    {
        string root=Path.Combine(Path.GetTempPath(),"san14-season-bundle-"+Guid.NewGuid().ToString("N"));
        try
        {
            string directory=SeasonNativeBundle.Extract(root);SeasonNativeBundle.VerifyDirectory(directory);
            Assert.Equal(directory,SeasonNativeBundle.Extract(root));
            string path=Path.Combine(directory,file);byte[] bytes=File.ReadAllBytes(path);bytes[0]^=1;File.WriteAllBytes(path,bytes);
            Assert.Throws<InvalidDataException>(()=>SeasonNativeBundle.VerifyDirectory(directory));
            Assert.Throws<InvalidDataException>(()=>SeasonNativeBundle.Extract(root));Assert.Equal(bytes,File.ReadAllBytes(path));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    // What the editor starts in the game by name: the session, and its recovery when the session could not finish it.
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void EveryPackagedDllExportsItsSessionAndItsRecovery(bool november)
    {
        var profile=november?GameBuildProfiles.NovemberNative:GameBuildProfiles.Current;
        string root=Path.Combine(Path.GetTempPath(),"san14-bundle-exports-"+Guid.NewGuid().ToString("N"));
        try
        {
            string season=Path.Combine(SeasonNativeBundle.Extract(Path.Combine(root,"season"),profile),"SeasonBridge.dll");
            string environment=Path.Combine(EnvironmentNativeBundle.Extract(Path.Combine(root,"environment"),profile),"EnvironmentBridge.dll");
            uint[] entries=[SeasonNativeProcess.ExportRva(season,"SeasonBridgeSession"),SeasonNativeProcess.ExportRva(season,"SeasonBridgeRecover"),
                SeasonNativeProcess.ExportRva(environment,"EnvironmentSession"),SeasonNativeProcess.ExportRva(environment,"EnvironmentRecover")];
            Assert.DoesNotContain(0u,entries);
            Assert.NotEqual(entries[0],entries[1]);Assert.NotEqual(entries[2],entries[3]);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
