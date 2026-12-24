using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using UObj = UnityEngine.Object;

namespace SilverPinesTrainer
{
    [BepInPlugin("local.codex.silverpines.trainer", "Silver Pines Trainer", "1.3.0")]
    public sealed class TrainerPlugin : BasePlugin
    {
        public override void Load()
        {
            TrainerBehaviour.Logger = Log;
            var behaviour = AddComponent<TrainerBehaviour>();
            UObj.DontDestroyOnLoad(behaviour.gameObject);
            Log.LogInfo("Silver Pines Trainer 1.3.0 loaded: F6 first-person WASD, Space jump, mouse look; F7 camera distance; F8 release/capture mouse.");
        }
    }

    public sealed class TrainerBehaviour : MonoBehaviour
    {
        internal static ManualLogSource Logger;

        // Changed feature-state fields: these four toggles drive every requested feature.
        private bool flyEnabled;
        private bool showCodes = true;
        private bool showItems = true;
        private bool showEnemies = true;
        private bool showUi = true;
        private bool firstPersonEnabled;
        private bool mouseLookEnabled = true;
        private bool firstPersonKeyHeld;
        private bool mouseToggleKeyHeld;
        private bool mouseCaptured;
        private CursorLockMode previousCursorLock;
        private bool previousCursorVisible;
        private float lookYaw;
        private float lookPitch;
        private readonly FirstPersonBindings firstPersonBindings = new FirstPersonBindings();
        private CharacterInputPlayer movementInputOwner;
        private CharacterMovement depthMovementOwner;
        private float previousDepthOverride;
        private float appliedDepthOverride;
        private float depthOrigin;
        private float depthOffset;
        private float nextBindingCheck;

        private CharacterInputPlayer playerInput;
        private CharacterMovement playerMovement;
        private CharacterMovement attachedMovement;
        private float originalGravity;
        private bool originalCollisionDisabled;
        private bool originalMovementOverridden;
        private bool originalColliderEnabled;
        private float originalRigidGravity;
        private bool haveOriginalMovementState;

        private Camera firstPersonCamera;
        private CinemachineBrain firstPersonBrain;
        private CinemachineGameCameraController gameCameraController;
        private bool originalBrainEnabled;
        private bool originalCameraPause;
        private bool originalOrthographic;
        private float originalOrthographicSize;
        private float originalFieldOfView;
        private float originalNearClip;
        private Vector3 originalCameraPosition;
        private Quaternion originalCameraRotation;
        private bool haveOriginalCameraState;
        private readonly List<SpriteRenderer> hiddenPlayerSprites = new List<SpriteRenderer>();
        private readonly List<bool> hiddenPlayerSpriteStates = new List<bool>();
        private readonly float[] firstPersonDistances = { 0.6f, 1.5f, 3.0f, 5.0f };
        private int firstPersonDistanceIndex;

        private readonly List<ItemPickup> itemPickups = new List<ItemPickup>();
        private readonly List<EnemyPresence> enemies = new List<EnemyPresence>();
        private readonly List<CodeEntry> codes = new List<CodeEntry>();
        private float nextScanTime;
        private float radarRange = 60f;
        private string status = "Trainer ready";

        private const int VK_INSERT = 0x2D;
        private const int VK_F1 = 0x70;
        private const int VK_F2 = 0x71;
        private const int VK_F3 = 0x72;
        private const int VK_F4 = 0x73;
        private const int VK_F5 = 0x74;
        private const int VK_F6 = 0x75;
        private const int VK_F7 = 0x76;
        private const int VK_F8 = 0x77;
        private const int VK_SHIFT = 0x10;
        private const int VK_LEFT = 0x25;
        private const int VK_UP = 0x26;
        private const int VK_RIGHT = 0x27;
        private const int VK_DOWN = 0x28;
        private const int VK_A = 0x41;
        private const int VK_D = 0x44;
        private const int VK_E = 0x45;
        private const int VK_Q = 0x51;
        private const int VK_S = 0x53;
        private const int VK_W = 0x57;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        public TrainerBehaviour(IntPtr pointer) : base(pointer) { }

        private static bool KeyPressed(int key)
        {
            return (GetAsyncKeyState(key) & 1) != 0;
        }

        private static bool KeyHeld(int key)
        {
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        private void Update()
        {
            if (KeyPressed(VK_INSERT)) showUi = !showUi;
            if (KeyPressed(VK_F1)) SetFlyEnabled(!flyEnabled);
            if (KeyPressed(VK_F2)) showCodes = !showCodes;
            if (KeyPressed(VK_F3)) showItems = !showItems;
            if (KeyPressed(VK_F4)) showEnemies = !showEnemies;
            if (KeyPressed(VK_F5))
            {
                radarRange = radarRange < 45f ? 60f : radarRange < 90f ? 120f : 30f;
                status = "Radar range: " + radarRange.ToString("0") + "m";
            }
            bool firstPersonPressed = KeyHeld(VK_F6);
            bool mouseTogglePressed = KeyHeld(VK_F8);
            if (Application.isFocused && firstPersonPressed && !firstPersonKeyHeld)
                SetFirstPersonEnabled(!firstPersonEnabled);
            if (Application.isFocused && firstPersonEnabled && mouseTogglePressed && !mouseToggleKeyHeld)
            {
                mouseLookEnabled = !mouseLookEnabled;
                if (!mouseLookEnabled) ReleaseMouseLook(true);
                status = mouseLookEnabled ? "Mouse look enabled" : "Mouse released - F8 to capture";
            }
            firstPersonKeyHeld = firstPersonPressed;
            mouseToggleKeyHeld = mouseTogglePressed;
            if (KeyPressed(VK_F7))
            {
                firstPersonDistanceIndex = (firstPersonDistanceIndex + 1) % firstPersonDistances.Length;
                status = "First-person camera distance: " + firstPersonDistances[firstPersonDistanceIndex].ToString("0.0");
            }

            if (Time.unscaledTime >= nextScanTime)
            {
                nextScanTime = Time.unscaledTime + 1.0f;
                ScanLoadedWorld();
            }

            if (flyEnabled) UpdateFlying();
            if (firstPersonEnabled && playerInput != null)
            {
                EnsureFirstPersonBindings();
                ApplyFirstPersonControls(false);
            }
        }

        private void FixedUpdate()
        {
            if (firstPersonEnabled) ApplyFirstPersonControls(true);
        }

        private void LateUpdate()
        {
            if (firstPersonEnabled) UpdateFirstPersonCamera();
        }

        private void OnDisable()
        {
            RestoreFirstPersonControls();
            RestoreMovement();
            RestoreFirstPersonCamera();
        }

        private void OnDestroy()
        {
            RestoreFirstPersonControls();
            RestoreMovement();
            RestoreFirstPersonCamera();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) ReleaseMouseLook(false);
        }

        private void SetFlyEnabled(bool enabled)
        {
            if (enabled && firstPersonEnabled) SetFirstPersonEnabled(false);
            flyEnabled = enabled;
            if (!flyEnabled) RestoreMovement();
            status = flyEnabled ? "Fly ON - WASD/arrows, Q/E depth, Shift boost" : "Fly OFF";
            Logger.LogInfo(status);
        }

        private void FindPlayer()
        {
            try
            {
                var inputs = Resources.FindObjectsOfTypeAll<CharacterInputPlayer>();
                for (int i = 0; i < inputs.Length; i++)
                {
                    var candidate = inputs[i];
                    if (candidate != null && candidate.gameObject != null && candidate.gameObject.scene.IsValid() && candidate.gameObject.activeInHierarchy)
                    {
                        playerInput = candidate;
                        playerMovement = candidate.m_characterMovement != null
                            ? candidate.m_characterMovement
                            : candidate.GetComponent<CharacterMovement>();
                        if (playerMovement != null) return;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogDebug("FindPlayer: " + ex.Message);
            }
            playerInput = null;
            playerMovement = null;
        }

        private void CaptureMovementState(CharacterMovement movement)
        {
            if (movement == null || attachedMovement == movement) return;
            RestoreMovement();
            attachedMovement = movement;
            originalGravity = movement.m_gravity;
            originalCollisionDisabled = movement.m_collisionDisabled;
            originalMovementOverridden = movement.m_movementOverriden;
            if (movement.m_collider != null)
                originalColliderEnabled = movement.m_collider.enabled;
            if (movement.m_rigidbody != null)
                originalRigidGravity = movement.m_rigidbody.gravityScale;
            haveOriginalMovementState = true;
        }

        private void UpdateFlying()
        {
            try
            {
                if (playerMovement == null || playerMovement.gameObject == null || !playerMovement.gameObject.activeInHierarchy)
                    FindPlayer();
                if (playerMovement == null)
                {
                    status = "Fly waiting for playable character";
                    return;
                }

                CaptureMovementState(playerMovement);
                playerMovement.m_gravity = 0f;
                playerMovement.m_collisionDisabled = true;
                playerMovement.m_movementOverriden = true;
                if (playerMovement.m_collider != null) playerMovement.m_collider.enabled = false;
                if (playerMovement.m_rigidbody != null)
                {
                    playerMovement.m_rigidbody.gravityScale = 0f;
                    playerMovement.m_rigidbody.linearVelocity = Vector2.zero;
                    playerMovement.m_rigidbody.angularVelocity = 0f;
                }

                float x = 0f;
                float y = 0f;
                float z = 0f;
                if (KeyHeld(VK_A) || KeyHeld(VK_LEFT)) x -= 1f;
                if (KeyHeld(VK_D) || KeyHeld(VK_RIGHT)) x += 1f;
                if (KeyHeld(VK_W) || KeyHeld(VK_UP)) y += 1f;
                if (KeyHeld(VK_S) || KeyHeld(VK_DOWN)) y -= 1f;
                if (KeyHeld(VK_Q)) z -= 1f;
                if (KeyHeld(VK_E)) z += 1f;
                float speed = KeyHeld(VK_SHIFT) ? 20f : 8f;
                var delta = new Vector3(x, y, z);
                if (delta.sqrMagnitude > 0.01f)
                {
                    delta = delta.normalized * speed * Time.unscaledDeltaTime;
                    playerMovement.transform.position = playerMovement.transform.position + delta;
                }
            }
            catch (Exception ex)
            {
                status = "Fly error: " + ex.Message;
                Logger.LogWarning(status);
            }
        }

        private void RestoreMovement()
        {
            if (!haveOriginalMovementState || attachedMovement == null) return;
            try
            {
                attachedMovement.m_gravity = originalGravity;
                attachedMovement.m_collisionDisabled = originalCollisionDisabled;
                attachedMovement.m_movementOverriden = originalMovementOverridden;
                if (attachedMovement.m_collider != null) attachedMovement.m_collider.enabled = originalColliderEnabled;
                if (attachedMovement.m_rigidbody != null) attachedMovement.m_rigidbody.gravityScale = originalRigidGravity;
            }
            catch (Exception ex)
            {
                Logger.LogDebug("RestoreMovement: " + ex.Message);
            }
            haveOriginalMovementState = false;
            attachedMovement = null;
        }

        private void SetFirstPersonEnabled(bool enabled)
        {
            firstPersonEnabled = enabled;
            if (firstPersonEnabled)
            {
                if (flyEnabled) SetFlyEnabled(false);
                mouseLookEnabled = true;
                nextBindingCheck = 0;
                FindPlayer();
                status = "WASD move | Space jump | Mouse look";
            }
            else
            {
                RestoreFirstPersonControls();
                RestoreFirstPersonCamera();
                status = "Experimental first-person OFF";
            }
            Logger.LogInfo(status);
        }

        private void CaptureFirstPersonCamera()
        {
            try
            {
                if (haveOriginalCameraState && firstPersonCamera != null) return;

                var controllers = Resources.FindObjectsOfTypeAll<CinemachineGameCameraController>();
                gameCameraController = null;
                for (int i = 0; i < controllers.Length; i++)
                {
                    var candidate = controllers[i];
                    if (candidate != null && candidate.gameObject != null && candidate.gameObject.scene.IsValid() && candidate.gameObject.activeInHierarchy)
                    {
                        gameCameraController = candidate;
                        break;
                    }
                }

                firstPersonCamera = gameCameraController != null && gameCameraController.m_camera != null
                    ? gameCameraController.m_camera
                    : Camera.main;
                if (firstPersonCamera == null)
                {
                    status = "First-person waiting for gameplay camera";
                    return;
                }

                firstPersonBrain = gameCameraController != null
                    ? gameCameraController.m_cinemachineBrain
                    : firstPersonCamera.GetComponent<CinemachineBrain>();
                originalCameraPause = gameCameraController != null && gameCameraController.m_pauseCameraFollow;
                originalBrainEnabled = firstPersonBrain != null && firstPersonBrain.enabled;
                originalOrthographic = firstPersonCamera.orthographic;
                originalOrthographicSize = firstPersonCamera.orthographicSize;
                originalFieldOfView = firstPersonCamera.fieldOfView;
                originalNearClip = firstPersonCamera.nearClipPlane;
                originalCameraPosition = firstPersonCamera.transform.position;
                originalCameraRotation = firstPersonCamera.transform.rotation;
                var forward = originalCameraRotation * Vector3.forward;
                lookYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
                lookPitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg, -80f, 80f);
                haveOriginalCameraState = true;

                if (gameCameraController != null) gameCameraController.SetPauseCameraFollow(true);
                if (firstPersonBrain != null) firstPersonBrain.enabled = false;
                HidePlayerSprites();
            }
            catch (Exception ex)
            {
                status = "First-person capture error: " + ex.Message;
                Logger.LogWarning(status);
            }
        }

        private void HidePlayerSprites()
        {
            RestorePlayerSprites();
            if (playerMovement == null) return;
            try
            {
                var sprites = playerMovement.GetComponentsInChildren<SpriteRenderer>(true);
                for (int i = 0; i < sprites.Length; i++)
                {
                    var sprite = sprites[i];
                    if (sprite == null) continue;
                    hiddenPlayerSprites.Add(sprite);
                    hiddenPlayerSpriteStates.Add(sprite.enabled);
                    sprite.enabled = false;
                }
            }
            catch (Exception ex)
            {
                Logger.LogDebug("HidePlayerSprites: " + ex.Message);
            }
        }

        private void RestorePlayerSprites()
        {
            for (int i = 0; i < hiddenPlayerSprites.Count; i++)
            {
                try
                {
                    if (hiddenPlayerSprites[i] != null) hiddenPlayerSprites[i].enabled = hiddenPlayerSpriteStates[i];
                }
                catch { }
            }
            hiddenPlayerSprites.Clear();
            hiddenPlayerSpriteStates.Clear();
        }

        private void UpdateMouseLook()
        {
            if (!mouseLookEnabled) return;

            var mouse = Mouse.current;
            if (mouse == null)
            {
                ReleaseMouseLook(false);
                return;
            }
            if (!mouseCaptured)
            {
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
                mouseCaptured = true;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                return; // Skip accumulated movement on the capture frame.
            }
            if (Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                return;
            }

            Vector2 delta = mouse.delta.ReadValue();
            MouseLookMath.ApplyDelta(ref lookYaw, ref lookPitch, delta.x, delta.y);
        }

        private void ReleaseMouseLook(bool showPointer)
        {
            if (!mouseCaptured) return;
            mouseCaptured = false;
            // Leave the cursor alone if the game or OS already changed it.
            if (Cursor.lockState != CursorLockMode.Locked) return;
            Cursor.lockState = showPointer ? CursorLockMode.None : previousCursorLock;
            Cursor.visible = showPointer || previousCursorVisible;
        }

        private void EnsureFirstPersonBindings()
        {
            if (Time.unscaledTime < nextBindingCheck) return;
            nextBindingCheck = Time.unscaledTime + 1f;
            try
            {
                var actions = GameInputManager.GameInputActions;
                if (actions == null) return;
                var player = actions.Player;
                if (firstPersonBindings.Apply(player.Jump, player.Dodge))
                    Logger.LogInfo("First-person Space jump binding applied.");
            }
            catch (Exception ex)
            {
                status = "Space binding error: " + ex.Message;
                Logger.LogWarning(status);
                nextBindingCheck = Time.unscaledTime + 5f;
            }
        }

        private void ApplyFirstPersonControls(bool physicsStep)
        {
            try
            {
                var input = playerInput;
                var movement = playerMovement;
                var keyboard = Keyboard.current;
                var menu = input != null ? input.m_gameMenuState : null;
                if (input == null || movement == null || keyboard == null || !input.isActiveAndEnabled ||
                    !haveOriginalCameraState || !Application.isFocused ||
                    Time.timeScale <= 0f || (menu != null && menu.IsInAnyMenu()) ||
                    !input.CanDoInput(false, false) || movement.MovementOverriden)
                {
                    RestoreMovementInput();
                    RestoreDepthOverride();
                    return;
                }

                if (movementInputOwner != input)
                {
                    RestoreMovementInput();
                    movementInputOwner = input;
                }
                int forward = (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0);
                int strafe = (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
                bool useStairs = movement.AttachedStairs != null || movement.m_isUsingStairs || movement.m_isNextToOptionalStairs;
                if (useStairs)
                {
                    RestoreDepthOverride();
                    input.m_movementInput = new Vector2(strafe, forward);
                    return;
                }

                FirstPersonMovementMath.Resolve(lookYaw, forward, strafe, out float worldX, out float depth);
                // Keep native X/Y movement, jumps and collisions. Z is a bounded lane offset, not 3D collision.
                input.m_movementInput = new Vector2(worldX, 0f);
                if (physicsStep) ApplyDepthOffset(movement, depth);
            }
            catch (Exception ex)
            {
                SetFirstPersonEnabled(false);
                status = "First-person controls error: " + ex.Message;
                Logger.LogWarning(status);
            }
        }

        private void ApplyDepthOffset(CharacterMovement movement, float depth)
        {
            if (movement.FixedDepthMovement || !movement.IsGrounded)
            {
                if (movement.FixedDepthMovement) RestoreDepthOverride();
                return;
            }
            if (depthMovementOwner != movement)
            {
                if (depthMovementOwner != null) RestoreDepthOverride();
                if (Mathf.Abs(depth) < 0.001f) return;
                previousDepthOverride = movement.ZForceDepthOverride;
                depthOrigin = movement.transform.position.z;
                depthOffset = 0f;
                depthMovementOwner = movement;
            }
            else if (!movement.ZForceDepthOverride.Equals(appliedDepthOverride))
            {
                // A game script took ownership of depth; leave its new value intact.
                depthMovementOwner = null;
                depthOffset = 0f;
                return;
            }
            if (Mathf.Abs(depth) < 0.001f) return;
            depthOffset = FirstPersonMovementMath.StepDepth(depthOffset, depth, Time.fixedDeltaTime);
            appliedDepthOverride = depthOrigin + depthOffset;
            movement.ZForceDepthOverride = appliedDepthOverride;
        }

        private void RestoreDepthOverride()
        {
            var movement = depthMovementOwner;
            depthMovementOwner = null;
            depthOffset = 0f;
            if (movement != null && movement.ZForceDepthOverride.Equals(appliedDepthOverride))
                movement.ZForceDepthOverride = previousDepthOverride;
        }

        private void RestoreMovementInput()
        {
            var owner = movementInputOwner;
            movementInputOwner = null;
            if (owner != null) owner.ReadDefaultStateInputs();
        }

        private void RestoreFirstPersonControls()
        {
            try { RestoreMovementInput(); } catch (Exception ex) { Logger.LogDebug("Restore input: " + ex.Message); }
            try { RestoreDepthOverride(); } catch (Exception ex) { Logger.LogDebug("Restore depth: " + ex.Message); }
            try { firstPersonBindings.Restore(); } catch (Exception ex) { Logger.LogWarning("Restore bindings: " + ex.Message); }
        }

        private void UpdateFirstPersonCamera()
        {
            try
            {
                if (playerMovement == null || playerMovement.gameObject == null || !playerMovement.gameObject.activeInHierarchy)
                    FindPlayer();
                if (playerMovement == null)
                {
                    RestoreFirstPersonCamera();
                    status = "First-person waiting for playable character";
                    return;
                }

                var menu = playerInput != null ? playerInput.m_gameMenuState : null;
                bool menuOpen = menu != null && menu.IsInAnyMenu();
                if (menuOpen || !Application.isFocused || Time.timeScale <= 0f)
                {
                    ReleaseMouseLook(menuOpen || Time.timeScale <= 0f);
                    return;
                }

                if (firstPersonCamera == null || !haveOriginalCameraState)
                {
                    haveOriginalCameraState = false;
                    CaptureFirstPersonCamera();
                }
                if (firstPersonCamera == null) return;
                UpdateMouseLook();

                if (firstPersonBrain != null) firstPersonBrain.enabled = false;
                firstPersonCamera.orthographic = false;
                firstPersonCamera.fieldOfView = 72f;
                firstPersonCamera.nearClipPlane = 0.01f;

                Vector3 originalForward = originalCameraRotation * Vector3.forward;
                if (originalForward.sqrMagnitude < 0.1f) originalForward = Vector3.forward;
                originalForward.Normalize();

                Vector3 eye = playerMovement.transform.position + Vector3.up * 0.72f;
                float distance = firstPersonDistances[firstPersonDistanceIndex];
                Vector3 cameraPosition = eye - originalForward * distance;
                firstPersonCamera.transform.SetPositionAndRotation(cameraPosition, Quaternion.Euler(lookPitch, lookYaw, 0f));

                if (hiddenPlayerSprites.Count == 0) HidePlayerSprites();
            }
            catch (Exception ex)
            {
                SetFirstPersonEnabled(false);
                status = "First-person update error: " + ex.Message;
                Logger.LogWarning(status);
            }
        }

        private void RestoreFirstPersonCamera()
        {
            ReleaseMouseLook(false);
            RestorePlayerSprites();
            if (!haveOriginalCameraState) return;
            try
            {
                if (firstPersonCamera != null)
                {
                    firstPersonCamera.orthographic = originalOrthographic;
                    firstPersonCamera.orthographicSize = originalOrthographicSize;
                    firstPersonCamera.fieldOfView = originalFieldOfView;
                    firstPersonCamera.nearClipPlane = originalNearClip;
                    firstPersonCamera.transform.position = originalCameraPosition;
                    firstPersonCamera.transform.rotation = originalCameraRotation;
                }
                if (firstPersonBrain != null) firstPersonBrain.enabled = originalBrainEnabled;
                if (gameCameraController != null) gameCameraController.SetPauseCameraFollow(originalCameraPause);
            }
            catch (Exception ex)
            {
                Logger.LogDebug("RestoreFirstPersonCamera: " + ex.Message);
            }
            haveOriginalCameraState = false;
            firstPersonCamera = null;
            firstPersonBrain = null;
            gameCameraController = null;
        }

        private void ScanLoadedWorld()
        {
            if (playerMovement == null || playerMovement.gameObject == null) FindPlayer();
            itemPickups.Clear();
            enemies.Clear();
            codes.Clear();

            try
            {
                var allItems = Resources.FindObjectsOfTypeAll<ItemPickup>();
                for (int i = 0; i < allItems.Length; i++)
                {
                    var item = allItems[i];
                    if (IsLiveSceneObject(item) && item.gameObject.activeInHierarchy && !item.ItemPickedup)
                        itemPickups.Add(item);
                }
            }
            catch (Exception ex) { Logger.LogDebug("Item scan: " + ex.Message); }

            try
            {
                var allEnemies = Resources.FindObjectsOfTypeAll<EnemyPresence>();
                for (int i = 0; i < allEnemies.Length; i++)
                {
                    var enemy = allEnemies[i];
                    if (IsLiveSceneObject(enemy) && enemy.gameObject.activeInHierarchy && !enemy.IsDead())
                        enemies.Add(enemy);
                }
            }
            catch (Exception ex) { Logger.LogDebug("Enemy scan: " + ex.Message); }

            try
            {
                var data = Resources.FindObjectsOfTypeAll<CodeCombinationMinigameData>();
                for (int i = 0; i < data.Length; i++)
                {
                    var entry = data[i];
                    if (!IsLiveSceneObject(entry)) continue;
                    AddCode(entry.gameObject.scene.name, entry.gameObject.name, entry.Code);
                }
                var games = Resources.FindObjectsOfTypeAll<CodeCombinationMinigame>();
                for (int i = 0; i < games.Length; i++)
                {
                    var game = games[i];
                    if (!IsLiveSceneObject(game)) continue;
                    AddCode(game.gameObject.scene.name, game.gameObject.name, game.m_targetCode);
                }
            }
            catch (Exception ex) { Logger.LogDebug("Code scan: " + ex.Message); }
        }

        private static bool IsLiveSceneObject(Component component)
        {
            return component != null && component.gameObject != null && component.gameObject.scene.IsValid();
        }

        private void AddCode(string scene, string objectName, string code)
        {
            if (String.IsNullOrWhiteSpace(code)) return;
            for (int i = 0; i < codes.Count; i++)
                if (codes[i].Code == code && codes[i].Scene == scene) return;
            codes.Add(new CodeEntry(scene, objectName, code));
        }

        private void OnGUI()
        {
            if (!showUi) return;
            try
            {
                DrawStatusPanel();
                DrawRadar();
                if (showCodes) DrawCodes();
            }
            catch (Exception ex)
            {
                Logger.LogDebug("OnGUI: " + ex.Message);
            }
        }

        private void DrawStatusPanel()
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.82f);
            GUI.Box(new Rect(12f, 12f, 470f, 158f), "");
            GUI.color = Color.white;
            GUI.Label(new Rect(24f, 18f, 445f, 24f), "SILVER PINES TRAINER 1.3");
            GUI.Label(new Rect(24f, 42f, 445f, 22f), "F1 Fly: " + OnOff(flyEnabled) + "   F2 Codes: " + OnOff(showCodes));
            GUI.Label(new Rect(24f, 64f, 445f, 22f), "F3 Items: " + OnOff(showItems) + "   F4 Enemies: " + OnOff(showEnemies));
            GUI.Label(new Rect(24f, 86f, 445f, 22f), "F5 Range " + radarRange.ToString("0") + "m   F6 First-person: " + OnOff(firstPersonEnabled));
            GUI.Label(new Rect(24f, 108f, 445f, 22f), "F7 Distance " + firstPersonDistances[firstPersonDistanceIndex].ToString("0.0") + "   F8 Mouse look: " + OnOff(firstPersonEnabled && mouseLookEnabled) + "   Insert Hide UI");
            GUI.Label(new Rect(24f, 130f, 445f, 22f), status);
            GUI.color = old;
        }

        private void DrawCodes()
        {
            float height = 48f + Math.Min(codes.Count, 12) * 21f;
            float x = 12f;
            float y = 180f;
            var old = GUI.color;
            GUI.color = new Color(0.05f, 0.02f, 0.12f, 0.88f);
            GUI.Box(new Rect(x, y, 520f, height), "");
            GUI.color = new Color(1f, 0.88f, 0.2f, 1f);
            GUI.Label(new Rect(x + 12f, y + 7f, 490f, 24f), "[F2] LOADED PASSWORDS / CODES (before interaction): " + codes.Count);
            GUI.color = Color.white;
            if (codes.Count == 0)
            {
                GUI.Label(new Rect(x + 12f, y + 29f, 490f, 22f), "No code object loaded yet; enter the area and it appears here before opening the lock.");
            }
            else
            {
                int count = Math.Min(codes.Count, 12);
                for (int i = 0; i < count; i++)
                {
                    var code = codes[i];
                    GUI.Label(new Rect(x + 12f, y + 30f + i * 21f, 495f, 21f), code.Code + "  |  " + code.Scene + " / " + code.Name);
                }
            }
            GUI.color = old;
        }

        private void DrawRadar()
        {
            const float size = 230f;
            float x = Screen.width - size - 18f;
            float y = 18f;
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.72f);
            GUI.Box(new Rect(x, y, size, size + 46f), "");
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 9f, y + 4f, size - 18f, 22f), "RADAR  " + radarRange.ToString("0") + "m   I:" + itemPickups.Count + "  E:" + enemies.Count);

            float cx = x + size * 0.5f;
            float cy = y + 27f + (size - 32f) * 0.5f;
            GUI.color = new Color(0.2f, 0.75f, 1f, 1f);
            GUI.DrawTexture(new Rect(cx - 3f, cy - 3f, 7f, 7f), Texture2D.whiteTexture);

            if (playerMovement != null)
            {
                var origin = playerMovement.transform.position;
                if (showItems)
                {
                    GUI.color = new Color(1f, 0.88f, 0.15f, 1f);
                    for (int i = 0; i < itemPickups.Count; i++)
                        DrawRadarDot(itemPickups[i].transform.position - origin, cx, cy, size, 5f);
                }
                if (showEnemies)
                {
                    GUI.color = new Color(1f, 0.15f, 0.15f, 1f);
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        var root = enemies[i].RootTransform;
                        DrawRadarDot((root != null ? root.position : enemies[i].transform.position) - origin, cx, cy, size, 7f);
                    }
                }
            }
            GUI.color = new Color(1f, 0.88f, 0.15f, 1f);
            GUI.Label(new Rect(x + 9f, y + size + 4f, size - 18f, 20f), "Yellow=item");
            GUI.color = new Color(1f, 0.2f, 0.2f, 1f);
            GUI.Label(new Rect(x + 116f, y + size + 4f, size - 125f, 20f), "Red=enemy");
            GUI.color = old;
        }

        private void DrawRadarDot(Vector3 delta, float cx, float cy, float size, float dotSize)
        {
            float radius = (size - 42f) * 0.5f;
            float px = delta.x / radarRange * radius;
            float py = -delta.y / radarRange * radius;
            float length = Mathf.Sqrt(px * px + py * py);
            if (length > radius)
            {
                px = px / length * radius;
                py = py / length * radius;
            }
            GUI.DrawTexture(new Rect(cx + px - dotSize * 0.5f, cy + py - dotSize * 0.5f, dotSize, dotSize), Texture2D.whiteTexture);
        }

        private static string OnOff(bool value)
        {
            return value ? "ON" : "OFF";
        }

        private sealed class CodeEntry
        {
            internal readonly string Scene;
            internal readonly string Name;
            internal readonly string Code;

            internal CodeEntry(string scene, string name, string code)
            {
                Scene = scene ?? "?";
                Name = name ?? "?";
                Code = code ?? "?";
            }
        }
    }

    internal static class MouseLookMath
    {
        internal static void ApplyDelta(ref float yaw, ref float pitch, float dx, float dy)
        {
            const float degreesPerPixel = 0.16f;
            if (!float.IsFinite(dx) || !float.IsFinite(dy)) return;
            yaw = (yaw + dx * degreesPerPixel) % 360f;
            if (yaw < 0f) yaw += 360f;
            pitch = Math.Clamp(pitch - dy * degreesPerPixel, -80f, 80f);
        }
    }

    internal static class FirstPersonMovementMath
    {
        internal static void Resolve(float yaw, int forward, int strafe, out float worldX, out float depth)
        {
            float radians = yaw * (MathF.PI / 180f);
            float sin = MathF.Sin(radians);
            float cos = MathF.Cos(radians);
            float scale = forward != 0 && strafe != 0 ? 0.70710678f : 1f;
            worldX = (forward * sin + strafe * cos) * scale;
            depth = (forward * cos - strafe * sin) * scale;
        }

        internal static float StepDepth(float offset, float input, float seconds)
        {
            return Math.Clamp(offset + input * 2.5f * seconds, -1.25f, 1.25f);
        }
    }

    internal sealed class FirstPersonBindings
    {
        private const string SpacePath = "<Keyboard>/space";
        private const string AltPath = "<Keyboard>/alt";
        private readonly List<BindingSnapshot> changes = new List<BindingSnapshot>();
        private InputAction activeJump;
        private InputAction activeDodge;

        internal bool Apply(InputAction jump, InputAction dodge)
        {
            if (jump == null || dodge == null) return false;
            if (activeJump != null && activeDodge != null &&
                activeJump.Pointer == jump.Pointer && activeDodge.Pointer == dodge.Pointer) return false;
            Restore();

            int keyboardSlot = -1;
            int blankSlot = -1;
            var bindings = jump.bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (binding.isComposite || binding.isPartOfComposite) continue;
                if (IsSpace(binding.effectivePath)) { keyboardSlot = i; break; }
                if (keyboardSlot < 0 && IsKeyboard(binding.effectivePath)) keyboardSlot = i;
                if (blankSlot < 0 && String.IsNullOrEmpty(binding.effectivePath) &&
                    (binding.groups ?? "").IndexOf("Keyboard&Mouse", StringComparison.OrdinalIgnoreCase) >= 0)
                    blankSlot = i;
            }
            if (keyboardSlot < 0) keyboardSlot = blankSlot;
            if (keyboardSlot < 0) throw new InvalidOperationException("No keyboard jump slot");

            var originalJump = bindings[keyboardSlot].effectivePath;
            string dodgePath = IsKeyboard(originalJump) && !IsSpace(originalJump) ? originalJump : AltPath;
            try
            {
                var dodgeBindings = dodge.bindings;
                for (int i = 0; i < dodgeBindings.Count; i++)
                {
                    var binding = dodgeBindings[i];
                    if (IsSpace(binding.effectivePath))
                    {
                        SaveAndSet(dodge, i, binding, dodgePath);
                        dodgePath = "";
                    }
                }
                if (!IsSpace(originalJump)) SaveAndSet(jump, keyboardSlot, bindings[keyboardSlot], SpacePath);
                activeJump = jump;
                activeDodge = dodge;
                return true;
            }
            catch
            {
                Restore();
                throw;
            }
        }

        private static bool IsKeyboard(string path)
        {
            return !String.IsNullOrEmpty(path) && path.StartsWith("<Keyboard>/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSpace(string path)
        {
            return String.Equals(path, SpacePath, StringComparison.OrdinalIgnoreCase);
        }

        private void SaveAndSet(InputAction action, int index, InputBinding binding, string newPath)
        {
            changes.Add(new BindingSnapshot(action, index, binding.overridePath,
                binding.overrideInteractions, binding.overrideProcessors, newPath));
            SetOverride(action, index, newPath, binding.overrideInteractions, binding.overrideProcessors);
        }

        private static void SetOverride(InputAction action, int index, string path, string interactions, string processors)
        {
            var binding = new InputBinding { overridePath = path, overrideInteractions = interactions, overrideProcessors = processors };
            InputActionRebindingExtensions.ApplyBindingOverride(action, index, binding);
        }

        internal void Restore()
        {
            Exception firstError = null;
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                var old = changes[i];
                try
                {
                    if (old.Action != null && old.Index < old.Action.bindings.Count &&
                        String.Equals(old.Action.bindings[old.Index].overridePath, old.AppliedPath, StringComparison.Ordinal))
                        SetOverride(old.Action, old.Index, old.Path, old.Interactions, old.Processors);
                }
                catch (Exception ex) { if (firstError == null) firstError = ex; }
            }
            changes.Clear();
            activeJump = null;
            activeDodge = null;
            if (firstError != null) throw firstError;
        }

        private sealed class BindingSnapshot
        {
            internal readonly InputAction Action;
            internal readonly int Index;
            internal readonly string Path, Interactions, Processors, AppliedPath;

            internal BindingSnapshot(InputAction action, int index, string path, string interactions, string processors, string appliedPath)
            {
                Action = action;
                Index = index;
                Path = path;
                Interactions = interactions;
                Processors = processors;
                AppliedPath = appliedPath;
            }
        }
    }
}
