using Snap.Hutao.Remastered.Service.Plugin;
using System.IO;

namespace Snap.Hutao.Remastered.Test.RuntimeBehavior;

[TestClass]
public sealed class CameraProfileTest
{
    private static Dictionary<string, object> Settings() => new()
    {
        ["enableFreeCam"] = false, ["freeCamKey"] = 109, ["freeCamModifier"] = 2,
        ["enableFreeCamLock"] = false, ["freeCamLockKey"] = 46, ["freeCamLockModifier"] = 0,
        ["freeCamMoveSpeed"] = "15.95", ["freeCamSprintMult"] = "3",
        ["freeCamMouseSensitivity"] = "0.12", ["freeCamPitchLimit"] = "89",
    };

    [TestMethod]
    public void DisabledCameraNeverContributesEvenWhenLockIsRemembered()
    {
        var values = Settings();
        Assert.IsNull(CameraProfile.Create(values, "7.3.0"));
        values["enableFreeCamLock"] = true;
        Assert.IsNull(CameraProfile.Create(values, "7.4.0"));
    }

    [TestMethod]
    public void OnlyCameraSwitchesAreEnabled()
    {
        var values = Settings();
        values["enableFreeCam"] = true;
        values["enableFreeCamLock"] = true;
        var lines = CameraProfile.Create(values, "7.3.0", 96, 2)!.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual("[Settings]", lines[0]);
        var fields = lines.Skip(1).Select(line => line.Split('=')).ToDictionary(parts => parts[0], parts => parts[1]);
        Assert.AreEqual(41, fields.Count);
        foreach (var pair in values)
        {
            Assert.AreEqual(pair.Value is bool ? "1" : pair.Value.ToString(), fields[pair.Key]);
        }
        foreach (var pair in fields.Where(p => !values.ContainsKey(p.Key) && p.Key is not ("targetFov" or "targetFps")))
            Assert.AreEqual("0", pair.Value);
    }

    [TestMethod]
    public void RejectsConflictsAndUnmatchedGameVersions()
    {
        var values = Settings();
        values["enableFreeCam"] = true;
        Assert.Throws<InvalidDataException>(() => CameraProfile.Create(values, "7.4.0"));
        Assert.Throws<InvalidDataException>(() => CameraProfile.Create(values, "7.3.0", 109, 2));
        values["enableFreeCamLock"] = true;
        values["freeCamLockModifier"] = 2;
        values["freeCamLockKey"] = 109;
        Assert.Throws<InvalidDataException>(() => CameraProfile.Create(values, "7.3.0"));
    }

    [TestMethod]
    [DataRow("0.05", "1", "0.01", "30")]
    [DataRow("15.95", "3.1", "0.12", "89")]
    [DataRow("100", "100", "10", "89")]
    public void AcceptsExactDecimalSteps(string speed, string sprint, string sensitivity, string pitch)
    {
        var values = Settings();
        values["enableFreeCam"] = true;
        values["freeCamMoveSpeed"] = speed;
        values["freeCamSprintMult"] = sprint;
        values["freeCamMouseSensitivity"] = sensitivity;
        values["freeCamPitchLimit"] = pitch;
        Assert.IsNotNull(CameraProfile.Create(values, "7.3.0"));
    }

    [TestMethod]
    [DataRow("freeCamMoveSpeed", "0.04")]
    [DataRow("freeCamSprintMult", "1.01")]
    [DataRow("freeCamPitchLimit", "90")]
    [DataRow("freeCamMouseSensitivity", "NaN")]
    [DataRow("freeCamMouseSensitivity", "0.12\nhideUID=1")]
    public void RejectsInvalidNumbers(string field, string input)
    {
        var values = Settings();
        values["enableFreeCam"] = true;
        values[field] = input;
        Assert.Throws<InvalidDataException>(() => CameraProfile.Create(values, "7.3.0"));
    }
}
