using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using PolyBridgeCoop.Coop;
using UnityEngine;

namespace PolyBridgeCoop.Diagnostics
{
    /// <summary>
    /// Command-line driven end-to-end test, so two game instances on one PC can exercise the real sync.
    /// Arguments (all optional): --coop-name=NAME --coop-host | --coop-join=IP --coop-level=LEVEL
    ///   --coop-test=DIR   run the scripted scenario, write dumps/screenshots to DIR and quit.
    /// Scenario: host builds piece A on its bridge; guest waits for it, switches to the host's bridge,
    /// builds piece B there, then switches back and builds piece C on its own bridge.
    /// Both end with the same two bridges if sync works.
    /// </summary>
    public sealed class AutoTest : MonoBehaviour
    {
        private CoopController _coop;
        private string _level;
        private string _outDir;
        private bool _host;
        private string _join;

        public static AutoTest TryStart(GameObject host, CoopController coop)
        {
            var args = Args();
            if (!args.ContainsKey("coop-host") && !args.ContainsKey("coop-join") && !args.ContainsKey("coop-level"))
            {
                return null;
            }
            var test = host.AddComponent<AutoTest>();
            test._coop = coop;
            test._host = args.ContainsKey("coop-host");
            args.TryGetValue("coop-join", out test._join);
            args.TryGetValue("coop-level", out test._level);
            args.TryGetValue("coop-test", out test._outDir);
            CoopLog.Info("AutoTest: host=" + test._host + " join=" + test._join + " level=" + test._level + " out=" + test._outDir);
            return test;
        }

        /// <summary>--key=value and --flag arguments of this process.</summary>
        public static Dictionary<string, string> Args()
        {
            var result = new Dictionary<string, string>();
            foreach (var arg in Environment.GetCommandLineArgs())
            {
                if (!arg.StartsWith("--coop-"))
                {
                    continue;
                }
                var eq = arg.IndexOf('=');
                result[eq < 0 ? arg.Substring(2) : arg.Substring(2, eq - 2)] = eq < 0 ? string.Empty : arg.Substring(eq + 1);
            }
            return result;
        }

        private IEnumerator Start()
        {
            // Main menu first, then the level.
            yield return StartCoroutine(Wait(() => UnityEngine.Object.FindObjectOfType<LevelManager>() != null, 60f, "LevelManager"));
            yield return new WaitForSeconds(3f);
            if (_host)
            {
                _coop.Host();
            }
            else if (!string.IsNullOrEmpty(_join))
            {
                _coop.Join(_join);
            }
            if (!string.IsNullOrEmpty(_level))
            {
                CoopLog.Info("AutoTest: loading " + _level);
                UnityEngine.Object.FindObjectOfType<LevelManager>().LoadLevelByName(_level);
            }
            if (string.IsNullOrEmpty(_outDir))
            {
                yield break;
            }

            yield return StartCoroutine(Wait(() => _coop.IsSettled, 60f, "level settled"));
            yield return StartCoroutine(Wait(() => _coop.IsConnected && _coop.Partner.LevelKey == _coop.LevelKey, 60f, "partner on the same level"));
            yield return new WaitForSeconds(2f);
            Shot("1-start");

            if (_host)
            {
                Build(0);
                CoopLog.Info("AutoTest: host built piece A");
                // Keep pinging, alternating between a visible spot and one far off screen, for the guest's screenshots.
                var spot = FirstAnchor();
                for (var i = 0; i < 12; i++)
                {
                    _coop.SendPing(i % 4 < 2 ? spot + new Vector2(2f, 2f) : spot + new Vector2(500f, 40f));
                    yield return new WaitForSeconds(1f);
                }
            }
            else
            {
                yield return StartCoroutine(Wait(() => _coop.GetBridge(_coop.PartnerSlot)?.Version > 1, 30f, "host's piece A"));
                yield return new WaitForSeconds(1f);
                _coop.SwapView();
                yield return new WaitForSeconds(2f);
                Shot("2-on-host-bridge");
                yield return new WaitForSeconds(2f);
                Shot("2b-on-host-bridge");
                Build(1);
                CoopLog.Info("AutoTest: guest built piece B on the host's bridge");
                yield return new WaitForSeconds(3f);
                _coop.SwapView();
                yield return new WaitForSeconds(2f);
                Build(2);
                CoopLog.Info("AutoTest: guest built piece C on its own bridge");
                yield return new WaitForSeconds(4f);
            }
            Shot("3-end");
            _coop.DumpState(_outDir);
            File.WriteAllText(Path.Combine(_outDir, (_host ? "host" : "guest") + ".done"), "ok");
            yield return new WaitForSeconds(1f);
            CoopLog.Info("AutoTest: done, quitting");
            Application.Quit();
        }

        /// <summary>Adds an anchor above the first static anchor and joins them with wood, like a player would.</summary>
        private void Build(int variant)
        {
            var world = _coop.Game.World;
            var statics = Traverse.Create(world).Field("_staticAnchors").GetValue<List<GameObject>>();
            var origin = statics[0].GetComponent<AnchorBehaviourScript>().origin;
            var at = origin + new Vector2(1f + variant, 1f + 0.5f * variant);
            Traverse.Create(world).Method("StartNewUndoOperation").GetValue();
            var anchor = world.CreateAnchorAtPosition(at, false);
            AccessTools.Method(typeof(WorldBehaviourScript), "ConnectAnchors").Invoke(world, new object[]
            {
                statics[0], anchor, WorldBehaviourScript.BrushType.BrushSegment, true, -1, false, false
            });
            _coop.MarkDirty();
        }

        private Vector2 FirstAnchor() =>
            Traverse.Create(_coop.Game.World).Field("_staticAnchors").GetValue<List<GameObject>>()[0].GetComponent<AnchorBehaviourScript>().origin;

        private void Shot(string name)
        {
            if (string.IsNullOrEmpty(_outDir))
            {
                return;
            }
            Directory.CreateDirectory(_outDir);
            Application.CaptureScreenshot(Path.Combine(_outDir, (_host ? "host" : "guest") + "-" + name + ".png"));
        }

        private static IEnumerator Wait(Func<bool> condition, float timeout, string what)
        {
            var until = Time.realtimeSinceStartup + timeout;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > until)
                {
                    CoopLog.Error("AutoTest: timed out waiting for " + what);
                    Application.Quit();
                    yield break;
                }
                yield return null;
            }
            CoopLog.Info("AutoTest: got " + what);
        }
    }
}
