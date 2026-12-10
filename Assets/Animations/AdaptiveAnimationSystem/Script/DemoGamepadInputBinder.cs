using UnityEngine;
using UnityEngine.InputSystem;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Demo-only runtime input binder for AdaptiveAnimation_Demo.
    /// Automatically pairs connected Gamepad/Joystick devices to Player1 & Player2 using
    /// Controls.inputactions ("Gamepad" scheme) without modifying GameplayPlayerSpawner,
    /// LocalPlayerInput, or any other scene. Supports 0, 1, or 2 gamepads, hot-plugging,
    /// and seamless live switching between Gamepad and KeyboardWASD/KeyboardArrows.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]
    [AddComponentMenu("TA/Adaptive Animation/Demo Gamepad Input Binder")]
    public sealed class DemoGamepadInputBinder : MonoBehaviour
    {
        private const string GamepadScheme = "Gamepad";
        private const string P1KeyboardScheme = "KeyboardWASD";
        private const string P2KeyboardScheme = "KeyboardArrows";
        private const string ActionMapName = "Player";

        [SerializeField, Range(0.15f, 0.8f)] private float stickClaimThreshold = 0.35f;
        [SerializeField, Min(0.1f)] private float releaseCooldownSeconds = 1.0f;
        [SerializeField] private bool logPairingChanges = true;

        private readonly PlayerInput[] players = new PlayerInput[2];
        private readonly Gamepad[] assignedGamepads = new Gamepad[2];
        private readonly float[] lastReleasedKeyboardAt = { -10f, -10f };
        private bool resolved;

        private void OnEnable()
        {
            InputSystem.onDeviceChange += OnDeviceChange;
        }

        private void OnDisable()
        {
            InputSystem.onDeviceChange -= OnDeviceChange;
        }

        private void Start()
        {
            ResolveActivePlayers();
            AssignInitialDevices();
            resolved = true;
        }

        private void Update()
        {
            if (!resolved) return;
            if (!players[0] || !players[1])
                ResolveActivePlayers();

            HandleKeyboardReclaim();
            HandleGamepadClaim();
        }

        public void RefreshBindings()
        {
            ResolveActivePlayers();
            AssignInitialDevices();
        }

        private void ResolveActivePlayers()
        {
            players[0] = null;
            players[1] = null;

            var all = FindObjectsOfType<PlayerInput>(false);
            for (int i = 0; i < all.Length; i++)
            {
                var pi = all[i];
                if (!pi || !pi.isActiveAndEnabled) continue;
                if (pi.name == "Player1" || (players[0] == null && pi.playerIndex == 0))
                    players[0] = pi;
                else if (pi.name == "Player2" || (players[1] == null && pi.playerIndex == 1))
                    players[1] = pi;
            }
        }

        private void AssignInitialDevices()
        {
            var pads = Gamepad.all;
            int padCount = pads.Count;

            // Preserve explicit MainMenu Gamepad assignments if already paired and still connected.
            for (int i = 0; i < 2; i++)
            {
                if (!players[i]) continue;
                if (players[i].currentControlScheme == GamepadScheme && players[i].devices.Count > 0 &&
                    players[i].devices[0] is Gamepad existing && existing.added)
                {
                    assignedGamepads[i] = existing;
                }
            }

            // Pair available connected gamepads to P1 then P2.
            for (int p = 0; p < padCount; p++)
            {
                Gamepad pad = pads[p];
                if (pad == null || !pad.added || IsPadAssigned(pad)) continue;

                int openSlot = FindSlotWithoutGamepad(-1);
                if (openSlot >= 0)
                    PairGamepad(openSlot, pad);
            }

            // Ensure any player without a gamepad stays cleanly isolated on its keyboard scheme.
            for (int i = 0; i < 2; i++)
            {
                if (assignedGamepads[i] == null && players[i])
                    PairKeyboard(i);
            }
        }

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (!Application.isPlaying || !resolved) return;
            if (!(device is Gamepad pad)) return;

            if (change == InputDeviceChange.Added || change == InputDeviceChange.Reconnected)
            {
                if (!IsPadAssigned(pad))
                {
                    int openSlot = FindSlotWithoutGamepad(-1);
                    if (openSlot >= 0)
                        PairGamepad(openSlot, pad);
                }
            }
            else if (change == InputDeviceChange.Removed || change == InputDeviceChange.Disconnected)
            {
                for (int i = 0; i < 2; i++)
                {
                    if (assignedGamepads[i] == pad)
                    {
                        assignedGamepads[i] = null;
                        PairKeyboard(i);
                    }
                }
            }
        }

        private void HandleKeyboardReclaim()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            bool p1KbActive = kb.wKey.wasPressedThisFrame || kb.aKey.wasPressedThisFrame ||
                              kb.sKey.wasPressedThisFrame || kb.dKey.wasPressedThisFrame ||
                              kb.fKey.wasPressedThisFrame || kb.eKey.wasPressedThisFrame;
            if (p1KbActive && assignedGamepads[0] != null)
            {
                assignedGamepads[0] = null;
                lastReleasedKeyboardAt[0] = Time.unscaledTime;
                PairKeyboard(0);
            }

            bool p2KbActive = kb.upArrowKey.wasPressedThisFrame || kb.downArrowKey.wasPressedThisFrame ||
                              kb.leftArrowKey.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame ||
                              kb.rightCtrlKey.wasPressedThisFrame || kb.rightShiftKey.wasPressedThisFrame;
            if (p2KbActive && assignedGamepads[1] != null)
            {
                assignedGamepads[1] = null;
                lastReleasedKeyboardAt[1] = Time.unscaledTime;
                PairKeyboard(1);
            }
        }

        private void HandleGamepadClaim()
        {
            var pads = Gamepad.all;
            for (int p = 0; p < pads.Count; p++)
            {
                Gamepad pad = pads[p];
                if (pad == null || !pad.added || IsPadAssigned(pad)) continue;
                if (!HasActiveGamepadInput(pad)) continue;

                // Prefer a keyboard slot that didn't just switch off gamepad within the cooldown window.
                int targetSlot = FindSlotWithoutGamepadWithCooldown();
                if (targetSlot >= 0)
                    PairGamepad(targetSlot, pad);
            }
        }

        private bool HasActiveGamepadInput(Gamepad pad)
        {
            if (pad.leftStick.ReadValue().sqrMagnitude >= stickClaimThreshold * stickClaimThreshold) return true;
            if (pad.rightStick.ReadValue().sqrMagnitude >= stickClaimThreshold * stickClaimThreshold) return true;
            if (pad.dpad.ReadValue().sqrMagnitude >= 0.25f) return true;
            return pad.buttonSouth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame ||
                   pad.buttonNorth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame ||
                   pad.leftShoulder.wasPressedThisFrame || pad.rightShoulder.wasPressedThisFrame ||
                   pad.leftTrigger.ReadValue() > 0.5f || pad.rightTrigger.ReadValue() > 0.5f ||
                   pad.startButton.wasPressedThisFrame;
        }

        private bool IsPadAssigned(Gamepad pad) => assignedGamepads[0] == pad || assignedGamepads[1] == pad;

        private int FindSlotWithoutGamepad(int excludeSlot)
        {
            for (int i = 0; i < 2; i++)
                if (i != excludeSlot && players[i] && assignedGamepads[i] == null)
                    return i;
            return -1;
        }

        private int FindSlotWithoutGamepadWithCooldown()
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < 2; i++)
                if (players[i] && assignedGamepads[i] == null && now - lastReleasedKeyboardAt[i] >= releaseCooldownSeconds)
                    return i;
            return FindSlotWithoutGamepad(-1);
        }

        private void PairGamepad(int slotIndex, Gamepad pad)
        {
            var pi = players[slotIndex];
            if (!pi || pad == null) return;

            assignedGamepads[slotIndex] = pad;
            pi.neverAutoSwitchControlSchemes = true;
            pi.SwitchCurrentControlScheme(GamepadScheme, pad);
            if (pi.currentActionMap == null || pi.currentActionMap.name != ActionMapName)
                pi.SwitchCurrentActionMap(ActionMapName);
            if (pi.currentActionMap != null && !pi.currentActionMap.enabled)
                pi.currentActionMap.Enable();

            if (logPairingChanges)
                Debug.Log($"[DemoGamepadInputBinder] Player{slotIndex + 1} paired to Gamepad '{pad.displayName}' ({pad.name}).", this);
        }

        private void PairKeyboard(int slotIndex)
        {
            var pi = players[slotIndex];
            var kb = Keyboard.current;
            if (!pi || kb == null) return;

            string scheme = slotIndex == 0 ? P1KeyboardScheme : P2KeyboardScheme;
            pi.neverAutoSwitchControlSchemes = true;
            pi.SwitchCurrentControlScheme(scheme, kb);
            if (pi.currentActionMap == null || pi.currentActionMap.name != ActionMapName)
                pi.SwitchCurrentActionMap(ActionMapName);
            if (pi.currentActionMap != null && !pi.currentActionMap.enabled)
                pi.currentActionMap.Enable();

            if (logPairingChanges)
                Debug.Log($"[DemoGamepadInputBinder] Player{slotIndex + 1} paired to Keyboard scheme '{scheme}'.", this);
        }
    }
}
