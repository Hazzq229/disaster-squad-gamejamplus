using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Verifies Gamepad/Joystick auto-pairing, hot-plugging, dual-controller isolation,
/// pre-connected startup pairing, and keyboard fallback in AdaptiveAnimation_Demo
/// without altering core mechanics.
/// </summary>
public class DemoGamepadInputTests
{
    private const string DemoScene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    private const string VirtualPadPrefix = "TestGamepad_";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private int nextVirtualPadId = 1;
    private object savedBackgroundBehavior;
    private object savedEditorInputBehavior;
    private bool hasSavedSettings;

    private void AllowBackgroundInputForTest()
    {
        var inputSystemType = T("UnityEngine.InputSystem.InputSystem");
        var settings = inputSystemType.GetProperty("settings", Flags).GetValue(null);
        var bgProp = settings.GetType().GetProperty("backgroundBehavior", Flags);
        var edProp = settings.GetType().GetProperty("editorInputBehaviorInPlayMode", Flags);
        if (!hasSavedSettings)
        {
            savedBackgroundBehavior = bgProp.GetValue(settings);
            savedEditorInputBehavior = edProp.GetValue(settings);
            hasSavedSettings = true;
        }
        bgProp.SetValue(settings, Enum.Parse(bgProp.PropertyType, "IgnoreFocus"));
        edProp.SetValue(settings, Enum.Parse(edProp.PropertyType, "AllDeviceInputAlwaysGoesToGameView"));
    }

    private void RestoreBackgroundInput()
    {
        if (!hasSavedSettings) return;
        var inputSystemType = T("UnityEngine.InputSystem.InputSystem");
        var settings = inputSystemType.GetProperty("settings", Flags).GetValue(null);
        settings.GetType().GetProperty("backgroundBehavior", Flags).SetValue(settings, savedBackgroundBehavior);
        settings.GetType().GetProperty("editorInputBehaviorInPlayMode", Flags).SetValue(settings, savedEditorInputBehavior);
        hasSavedSettings = false;
    }

    private static Type T(string fullName) =>
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName)).First(t => t != null);

    private static object Prop(object o, string name) => o.GetType().GetProperty(name, Flags).GetValue(o);

    private static void ResetSession()
    {
        T("LocalCoopSession").GetMethod("Reset", Flags).Invoke(null, null);
    }

    private object AddVirtualGamepad()
    {
        var inputSystemType = T("UnityEngine.InputSystem.InputSystem");
        var inputDeviceType = T("UnityEngine.InputSystem.InputDevice");
        var addDevice = inputSystemType.GetMethod("AddDevice", new[] { typeof(string), typeof(string), typeof(string) });
        string padName = VirtualPadPrefix + (nextVirtualPadId++);
        var pad = addDevice.Invoke(null, new object[] { "Gamepad", padName, null });
        Assert.NotNull(pad, "Failed to create virtual Gamepad device.");
        inputSystemType.GetMethod("EnableDevice", new[] { inputDeviceType }).Invoke(null, new[] { pad });
        return pad;
    }

    private static void RemoveVirtualDevice(object device)
    {
        if (device == null) return;
        var inputSystemType = T("UnityEngine.InputSystem.InputSystem");
        var inputDeviceType = T("UnityEngine.InputSystem.InputDevice");
        var added = (bool)Prop(device, "added");
        if (added)
        {
            var removeMethod = inputSystemType.GetMethod("RemoveDevice", new[] { inputDeviceType });
            removeMethod.Invoke(null, new[] { device });
        }
    }

    private static void RemoveAllVirtualGamepads()
    {
        var gamepadType = T("UnityEngine.InputSystem.Gamepad");
        var allPads = (IEnumerable)gamepadType.GetProperty("all", Flags).GetValue(null);
        var toRemove = new List<object>();
        foreach (var pad in allPads)
        {
            var name = (string)Prop(pad, "name");
            if (!string.IsNullOrEmpty(name) && name.StartsWith(VirtualPadPrefix, StringComparison.Ordinal))
                toRemove.Add(pad);
        }
        foreach (var pad in toRemove)
            RemoveVirtualDevice(pad);
    }

    private static void SetGamepadLeftStick(object pad, Vector2 stick)
    {
        var inputSystemType = T("UnityEngine.InputSystem.InputSystem");
        var stateType = T("UnityEngine.InputSystem.LowLevel.GamepadState");

        object state = Activator.CreateInstance(stateType);
        stateType.GetField("leftStick", Flags).SetValue(state, stick);

        var queueMethod = inputSystemType.GetMethods(Flags)
            .First(m => m.Name == "QueueStateEvent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 3)
            .MakeGenericMethod(stateType);
        queueMethod.Invoke(null, new[] { pad, state, -1.0 });
    }

    private static Component FindActivePlayerInput(string playerName)
    {
        var piType = T("UnityEngine.InputSystem.PlayerInput");
        var all = UnityEngine.Object.FindObjectsOfType(piType, false);
        foreach (var obj in all)
        {
            var comp = obj as Component;
            if (comp != null && comp.gameObject.activeInHierarchy && comp.gameObject.name == playerName)
                return comp;
        }
        return null;
    }

    private static string GetScheme(Component playerInput) => (string)Prop(playerInput, "currentControlScheme");

    private static object GetFirstDevice(Component playerInput)
    {
        var devices = Prop(playerInput, "devices");
        int count = (int)Prop(devices, "Count");
        if (count == 0) return null;
        return devices.GetType().GetProperty("Item").GetValue(devices, new object[] { 0 });
    }

    private static Vector2 ReadMoveAction(Component playerInput)
    {
        var actions = Prop(playerInput, "actions");
        var findAction = actions.GetType().GetMethod("FindAction", new[] { typeof(string), typeof(bool) });
        var moveAction = findAction.Invoke(actions, new object[] { "Move", false });
        Assert.NotNull(moveAction, "Move action not found on PlayerInput.");
        var readVec2 = moveAction.GetType().GetMethods(Flags)
            .First(m => m.Name == "ReadValue" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
            .MakeGenericMethod(typeof(Vector2));
        return (Vector2)readVec2.Invoke(moveAction, null);
    }

    private static string DumpState(Component pi, object pad)
    {
        var actions = Prop(pi, "actions");
        var findAction = actions.GetType().GetMethod("FindAction", new[] { typeof(string), typeof(bool) });
        var moveAction = findAction.Invoke(actions, new object[] { "Move", false });
        var currentMap = Prop(pi, "currentActionMap");
        var bindingMask = Prop(actions, "bindingMask");
        var actDevices = Prop(actions, "devices");
        var controls = (IEnumerable)Prop(moveAction, "controls");
        var ctrlNames = new List<string>();
        foreach (var c in controls) ctrlNames.Add(c.ToString());

        var leftStick = Prop(pad, "leftStick");
        var readVec2 = leftStick.GetType().GetMethods(Flags)
            .First(m => m.Name == "ReadValue" && m.GetParameters().Length == 0);
        var padVal = readVec2.Invoke(leftStick, null);

        var padEnabled = Prop(pad, "enabled");
        var curUpdate = T("UnityEngine.InputSystem.LowLevel.InputState").GetProperty("currentUpdateType", Flags).GetValue(null);
        return $"scheme={GetScheme(pi)} map={(currentMap != null ? Prop(currentMap, "name") : "null")} " +
               $"mapEnabled={(currentMap != null ? Prop(currentMap, "enabled") : "null")} " +
               $"moveEnabled={Prop(moveAction, "enabled")} movePhase={Prop(moveAction, "phase")} " +
               $"padEnabled={padEnabled} curUpdate={curUpdate} " +
               $"controls=[{string.Join(",", ctrlNames)}] padLeftStick={padVal}";
    }

    private sealed class MoveProbe : MonoBehaviour
    {
        public Component PlayerInput;
        public Vector2 LastMove;

        private void Update()
        {
            if (PlayerInput != null)
                LastMove = ReadMoveAction(PlayerInput);
        }
    }

    private static MoveProbe AttachProbe(Component pi)
    {
        var probe = pi.gameObject.GetComponent<MoveProbe>();
        if (probe == null) probe = pi.gameObject.AddComponent<MoveProbe>();
        probe.PlayerInput = pi;
        probe.LastMove = Vector2.zero;
        return probe;
    }

    private static IEnumerator WaitFrames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        RemoveAllVirtualGamepads();
        RestoreBackgroundInput();
        ResetSession();
        if (Application.isPlaying) yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(DemoScene);
    }

    [UnityTest]
    public IEnumerator HotPlugDualGamepadsAndKeyboardFallbackWorkInDemo()
    {
        ResetSession();
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        AllowBackgroundInputForTest();
        yield return WaitFrames(5);

        var p1 = FindActivePlayerInput("Player1");
        var p2 = FindActivePlayerInput("Player2");
        Assert.NotNull(p1, "Active Player1 must be spawned by PlayerManager.");
        Assert.NotNull(p2, "Active Player2 must be spawned by PlayerManager.");
        var p1Probe = AttachProbe(p1);
        var p2Probe = AttachProbe(p2);

        // 0 gamepads: isolated keyboard schemes preserved.
        Assert.AreEqual("KeyboardWASD", GetScheme(p1), "P1 should default to KeyboardWASD with 0 gamepads.");
        Assert.AreEqual("KeyboardArrows", GetScheme(p2), "P2 should default to KeyboardArrows with 0 gamepads.");

        // Hot-plug Gamepad 1 -> auto-pairs to P1 while P2 stays on KeyboardArrows.
        var pad1 = AddVirtualGamepad();
        yield return WaitFrames(3);

        Assert.AreEqual("Gamepad", GetScheme(p1), "P1 should switch to Gamepad when first controller connects.");
        Assert.AreSame(pad1, GetFirstDevice(p1), "P1 should be paired specifically to pad1.");
        Assert.AreEqual("KeyboardArrows", GetScheme(p2), "P2 should remain on KeyboardArrows with 1 gamepad.");

        SetGamepadLeftStick(pad1, new Vector2(1f, 0f));
        yield return WaitFrames(2);
        Vector2 p1Move = p1Probe.LastMove;
        Vector2 p2Move = p2Probe.LastMove;
        Assert.Greater(p1Move.x, 0.8f, $"P1 Move action should read pad1 leftStick right, got {p1Move}. {DumpState(p1, pad1)}");
        Assert.Less(p2Move.magnitude, 0.05f, $"P2 must not receive P1 pad input, got {p2Move}.");

        // Hot-plug Gamepad 2 -> auto-pairs to P2 with independent input.
        var pad2 = AddVirtualGamepad();
        yield return WaitFrames(3);

        Assert.AreEqual("Gamepad", GetScheme(p2), "P2 should switch to Gamepad when second controller connects.");
        Assert.AreSame(pad2, GetFirstDevice(p2), "P2 should be paired specifically to pad2.");

        SetGamepadLeftStick(pad1, new Vector2(1f, 0f));
        SetGamepadLeftStick(pad2, new Vector2(0f, 1f));
        yield return WaitFrames(2);
        p1Move = p1Probe.LastMove;
        p2Move = p2Probe.LastMove;
        Assert.Greater(p1Move.x, 0.8f, $"P1 should keep reading pad1 independently, got {p1Move}.");
        Assert.Greater(p2Move.y, 0.8f, $"P2 Move action should read pad2 leftStick up, got {p2Move}.");

        // Unplug both gamepads -> clean fallback to isolated keyboard schemes.
        RemoveVirtualDevice(pad1);
        RemoveVirtualDevice(pad2);
        yield return WaitFrames(3);

        Assert.AreEqual("KeyboardWASD", GetScheme(p1), "P1 should fall back to KeyboardWASD after gamepad unplug.");
        Assert.AreEqual("KeyboardArrows", GetScheme(p2), "P2 should fall back to KeyboardArrows after gamepad unplug.");
    }

    [UnityTest]
    public IEnumerator PreConnectedGamepadsPairAutomaticallyOnDemoPlay()
    {
        ResetSession();
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        AllowBackgroundInputForTest();
        yield return WaitFrames(3);

        // Connect two gamepads, reset coop session, and reload demo scene from scratch
        // to exercise startup pairing when controllers are already plugged in before Start().
        var pad1 = AddVirtualGamepad();
        var pad2 = AddVirtualGamepad();
        ResetSession();
        EditorSceneManager.LoadSceneInPlayMode(DemoScene, new LoadSceneParameters(LoadSceneMode.Single));
        yield return WaitFrames(6);

        var p1 = FindActivePlayerInput("Player1");
        var p2 = FindActivePlayerInput("Player2");
        Assert.NotNull(p1, "Active Player1 must exist after scene load.");
        Assert.NotNull(p2, "Active Player2 must exist after scene load.");
        var p1Probe = AttachProbe(p1);
        var p2Probe = AttachProbe(p2);

        Assert.AreEqual("Gamepad", GetScheme(p1), "Pre-connected pad1 must auto-pair to P1 on startup.");
        Assert.AreEqual("Gamepad", GetScheme(p2), "Pre-connected pad2 must auto-pair to P2 on startup.");
        Assert.AreSame(pad1, GetFirstDevice(p1), "P1 must be paired to pad1.");
        Assert.AreSame(pad2, GetFirstDevice(p2), "P2 must be paired to pad2.");

        SetGamepadLeftStick(pad1, new Vector2(-1f, 0f));
        SetGamepadLeftStick(pad2, new Vector2(0f, -1f));
        yield return WaitFrames(2);

        Vector2 p1Move = p1Probe.LastMove;
        Vector2 p2Move = p2Probe.LastMove;
        Assert.Less(p1Move.x, -0.8f, $"P1 should read pre-connected pad1 leftStick left, got {p1Move}. {DumpState(p1, pad1)}");
        Assert.Less(p2Move.y, -0.8f, $"P2 should read pre-connected pad2 leftStick down, got {p2Move}. {DumpState(p2, pad2)}");
    }
}
