using System.Collections.Generic;
using HarmonyLib;
using PolyBridgeCoop.Coop;
using UnityEngine;
using UnityEngine.UI;

namespace PolyBridgeCoop.Game
{
    /// <summary>
    /// Every call into Poly Bridge's own code lives here, so the coop logic stays readable and
    /// a game update only breaks this file.
    /// Never use Singleton&lt;T&gt;.Instance for objects that may not exist: the game's singleton
    /// creates an empty one when it cannot find it.
    /// </summary>
    public sealed class GameAdapter
    {
        private WorldBehaviourScript _world;
        private LevelManager _levels;
        private DesktopUIManager _desktopUi;

        public WorldBehaviourScript World
        {
            get
            {
                if (_world == null)
                {
                    _world = Object.FindObjectOfType<WorldBehaviourScript>();
                }
                return _world;
            }
        }

        private LevelManager Levels
        {
            get
            {
                if (_levels == null)
                {
                    _levels = Object.FindObjectOfType<LevelManager>();
                }
                return _levels;
            }
        }

        /// <summary>Identifies the level being played, or null outside a playable level.</summary>
        public string LevelKey(out string displayName)
        {
            displayName = null;
            var world = World;
            var levels = Levels;
            if (world == null || levels == null || levels.currentActiveLevel == null || world.IsCreatorModeActive())
            {
                return null;
            }
            var level = levels.currentActiveLevel;
            // "Other" holds the main-menu intro, the trailer level and PolyTwitch; Workshop levels also use it.
            if (level.levelCategory == LevelManager.LevelCategory.Other && level.fileType != LevelManager.FileType.WorkshopItem)
            {
                return null;
            }
            displayName = string.IsNullOrEmpty(level.displayName) ? level.levelName : level.displayName;
            var key = level.levelCategory + "/" + level.fileType + "/" + level.levelName;
            if (level.fileType == LevelManager.FileType.WorkshopItem)
            {
                key += "/" + levels.GetWorkshopPublishedFileID();
            }
            if (level.levelCategory == LevelManager.LevelCategory.Sandbox)
            {
                key += "/" + levels.GetSandboxLayoutFilePath();
            }
            return key;
        }

        public string CurrentLevelName() => Levels?.currentActiveLevel?.levelName;

        public bool IsCampaignLevel(string levelKey) =>
            levelKey != null && !levelKey.StartsWith(LevelManager.LevelCategory.Sandbox + "/")
                             && !levelKey.StartsWith(LevelManager.LevelCategory.Other + "/")
                             && levelKey.Contains("/" + LevelManager.FileType.Scene + "/");

        public void LoadCampaignLevel(string levelName) => Levels?.LoadLevelByName(levelName);

        private static readonly AccessTools.FieldRef<WorldBehaviourScript, bool> Transitioning =
            AccessTools.FieldRefAccess<WorldBehaviourScript, bool>("transitioning");

        /// <summary>
        /// False while a level switch is under way: the level name has already changed but the scene
        /// may still hold the previous bridge.
        /// </summary>
        public bool IsLevelStable()
        {
            var world = World;
            return world != null && !Transitioning(world);
        }

        public bool IsSimulating => World != null && World.IsSimulating();

        /// <summary>True while a snapshot of the bridge would be meaningless (simulation, camera moves, level switch).</summary>
        public bool IsSnapshotBlocked()
        {
            var world = World;
            return world == null || world.IsSimulating() || world.IsCameraAnimating() || Transitioning(world);
        }

        /// <summary>True while the local player is in the middle of an action we must not yank away.</summary>
        public bool IsUserBusy()
        {
            var world = World;
            return world == null || world.IsDrawing() || world.IsPasting() || Input.GetMouseButton(0) || Input.GetMouseButton(1);
        }

        /// <summary>The bridge in the scene.</summary>
        public BridgeScene ReadScene() =>
            BridgeScene.Parse(UserProgressManager.GetJSONFromSaveFileString(World.SaveUserProgressToBase64String()));

        /// <summary>Writes a bridge to the current campaign level's autosave slot, as the game itself would.</summary>
        public void SaveAsAutosave(BridgeScene bridge)
        {
            var level = Levels?.currentActiveLevel;
            if (level == null || bridge == null || level.levelCategory == LevelManager.LevelCategory.Other
                || level.levelCategory == LevelManager.LevelCategory.Sandbox || level.fileType == LevelManager.FileType.WorkshopItem)
            {
                return;
            }
            var progress = Singleton<UserProgressManager>.Instance;
            // The loader returns its internal list: copy it before saving.
            var objects = new List<WorldBehaviourScript.ObjectSaveParameters>(progress.LoadLevelProgressFromJSONString(bridge.ToJson()));
            if (objects.Count > 0)
            {
                progress.SaveCampaignLevelProgressToFullFilePath(objects, progress.GetAutoSaveSlotForLevelName(level.levelName));
            }
        }

        /// <summary>Replaces the bridge in the scene. Returns the undo history that was in place before.</summary>
        public UndoHistory Apply(BridgeScene bridge, UndoHistory restore)
        {
            var before = CaptureUndo();
            // Clears the scene, loads the pieces and hydraulics, and refreshes the budget.
            World.PolyTwitchLoadSuggestion(bridge.ToJson());
            RestoreUndo(restore);
            return before;
        }

        public UndoHistory CaptureUndo()
        {
            var undo = Object.FindObjectOfType<UndoQueueBehaviourScript>();
            if (undo == null)
            {
                return new UndoHistory();
            }
            var t = Traverse.Create(undo);
            return new UndoHistory
            {
                Undo = new List<UndoQueueBehaviourScript.UndoOperation>(t.Field("_queue").GetValue<List<UndoQueueBehaviourScript.UndoOperation>>()),
                Redo = new List<UndoQueueBehaviourScript.UndoOperation>(t.Field("_redoQueue").GetValue<List<UndoQueueBehaviourScript.UndoOperation>>())
            };
        }

        public void RestoreUndo(UndoHistory history)
        {
            var undo = Object.FindObjectOfType<UndoQueueBehaviourScript>();
            if (undo == null || history == null)
            {
                return;
            }
            var t = Traverse.Create(undo);
            var queue = t.Field("_queue").GetValue<List<UndoQueueBehaviourScript.UndoOperation>>();
            var redo = t.Field("_redoQueue").GetValue<List<UndoQueueBehaviourScript.UndoOperation>>();
            queue.Clear();
            queue.AddRange(history.Undo);
            redo.Clear();
            redo.AddRange(history.Redo);
            t.Method("UpdateCounts").GetValue();
        }

        /// <summary>Plays the game's "attention" sound, at the player's own sound volume.</summary>
        public void PlayPingSound()
        {
            var sounds = Object.FindObjectOfType<SFXManager>();
            if (sounds != null)
            {
                sounds.PlaySound(StaticStrings.SoundUIAttention);
            }
        }

        /// <summary>
        /// How far down, in pixels, the game's own top bar reaches in the part of the screen right of
        /// <paramref name="left"/>. 0 when it is hidden.
        /// </summary>
        public float TopBarBottom(float left)
        {
            if (_desktopUi == null)
            {
                _desktopUi = Object.FindObjectOfType<DesktopUIManager>();
            }
            var bar = _desktopUi != null ? _desktopUi.topBar : null;
            var canvas = bar != null && bar.activeInHierarchy ? bar.GetComponentInParent<Canvas>() : null;
            if (canvas == null)
            {
                return 0f;
            }
            canvas = canvas.rootCanvas;
            var cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var corners = new Vector3[4];
            var bottom = 0f;
            foreach (var graphic in bar.GetComponentsInChildren<Graphic>())
            {
                graphic.rectTransform.GetWorldCorners(corners); // bottom left, top left, top right, bottom right
                var low = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
                var high = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
                // Skip full-screen click catchers: only what sits along the top edge counts.
                if (high.x > left && low.x < Screen.width && low.y < Screen.height && high.y - low.y < Screen.height * 0.25f
                    && high.y > Screen.height * 0.75f)
                {
                    bottom = Mathf.Max(bottom, Screen.height - low.y);
                }
            }
            return bottom;
        }

        public bool TryMouseWorld(out Vector2 world)
        {
            world = Vector2.zero;
            if (World == null || Camera.main == null)
            {
                return false;
            }
            world = World.GetPosition(Input.mousePosition);
            return true;
        }

        public bool TryWorldToScreen(Vector2 world, out Vector2 screen)
        {
            screen = Vector2.zero;
            var cam = Camera.main;
            if (cam == null)
            {
                return false;
            }
            var p = cam.WorldToScreenPoint(new Vector3(world.x, world.y, 0f));
            if (p.z < 0f)
            {
                return false;
            }
            // GUI space has y pointing down.
            screen = new Vector2(p.x, Screen.height - p.y);
            return true;
        }
    }

    public sealed class UndoHistory
    {
        public List<UndoQueueBehaviourScript.UndoOperation> Undo = new List<UndoQueueBehaviourScript.UndoOperation>();
        public List<UndoQueueBehaviourScript.UndoOperation> Redo = new List<UndoQueueBehaviourScript.UndoOperation>();
    }
}
