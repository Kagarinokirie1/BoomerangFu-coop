using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    /// <summary>F1 面板：开房 / 加房 / 查看同步状态。</summary>
    public sealed partial class OnlinePanel : MonoBehaviour
    {
        public OnlineSession Session;
        public NetSyncBehaviour Sync;

        private Rect _window = new Rect(40f, 40f, 480f, 500f);
        private float _scale = 1f;
        private bool _visible = true;
        private bool _holdingCursor, _previousCursorVisible;
        private CursorLockMode _previousCursorLock;
        private string _ip = "127.0.0.1";
        private string _port = "27111";
        private string _status = "未连接";
        private CharacterType _peerChar = CharacterType.Sushi;

        /// <summary>2.25.75：状态行变化时打一行日志（表现层改动必须能靠日志验证，不能只靠眼看）。</summary>
        private string _statusLogged;

        /// <summary>2.25.72：回放延迟三档（毫秒）。静态只读，别在 OnGUI 里每帧 new。</summary>
        private static readonly float[] DelayTiers = { 0.10f, 0.08f, 0.06f };

        public void Toggle()
        {
            _visible = !_visible;
            if (!_visible) ReleaseCursor();
        }

        private void OnDisable() => ReleaseCursor();

        private void ReleaseCursor()
        {
            _pickerRequested = _pickerVisible = false;
            if (!_holdingCursor) return;
            Cursor.lockState = _previousCursorLock;
            Cursor.visible = _previousCursorVisible;
            _holdingCursor = false;
        }

        private void Update()
        {
            ReadInvite();
            if (Input.GetKeyDown(KeyCode.F1))
            {
                Toggle();
            }
            // 游戏会隐藏/锁定鼠标，面板开着的时候必须把指针放出来
            if (_visible)
            {
                if (!_holdingCursor)
                {
                    _previousCursorVisible = Cursor.visible;
                    _previousCursorLock = Cursor.lockState;
                    _holdingCursor = true;
                }
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            if (Session != null)
            {
                if (Session.Role == NetRole.None && _wasActive) _status = "已断开";
                _wasActive = Session.Role != NetRole.None;
                if (Session.Connected)
                {
                    // ★ 2.25.75：主机侧列全部在线客机的槽，别再用那个单值的「远端槽」。
                    if (Session.Role == NetRole.Host)
                    {
                        int n = Session.ActivePeerCount;
                        _status = n == 0
                            ? "主机中，等待客机接入"
                            : $"主机中，已连 {n} 个客机（{Session.PeerSlotLabels()}）";
                    }
                    else
                    {
                        _status = $"已连接主机（主机视角 P{(SlotMap.MySlotInHostView + 1)}）";
                    }
                }
                else if (Session.Role != NetRole.None)
                {
                    _status = Session.Role == NetRole.Host ? "主机待连接……" : "正在连接……";
                }
            }
            if (_status != _statusLogged)
            {
                _statusLogged = _status;
                Plugin.Log.LogInfo("[面板] 状态：" + _status);
            }
        }


        private void DrawHideSeekCurtain()
        {
            try
            {
                if (Session == null || !Session.Connected)
                {
                    return;
                }
                var sm = Singleton<SettingsManager>.Instance;
                if (sm == null || sm.matchType != SettingsManager.MatchType.HideAndSeek)
                {
                    return;
                }
                var gm = Singleton<GameManager>.Instance;
                if (gm == null || gm.gameState != GameManager.GameState.Playing)
                {
                    return;
                }
                if (!gm.IsInHidingPhase)
                {
                    return;
                }
                int seekers = 0;
                foreach (var p in gm.players)
                    if (p && Session.IsLocal(p.playerID) && p.IsSeeker) seekers++;
                if (seekers == 0) return;
                if (seekers < Session.LocalCount)
                {
                    GUI.Box(new Rect(Screen.width / 2f - 185, 12, 370, 34), "同屏可见躲藏位置，抓人者请闭眼 · " + RemainHideSecondsText(gm));
                    return;
                }
                var prev = GUI.color;
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
                GUI.color = prev;

                var big = new GUIStyle(GUI.skin.label);
                big.fontSize = Mathf.RoundToInt(Screen.height * 0.052f);
                big.alignment = TextAnchor.MiddleCenter;
                big.normal.textColor = Color.white;
                GUI.Label(new Rect(0f, Screen.height * 0.40f, Screen.width, big.fontSize * 1.6f),
                    "等待躲藏者藏好……", big);

                var small = new GUIStyle(big);
                small.fontSize = Mathf.RoundToInt(Screen.height * 0.030f);
                small.normal.textColor = new Color(0.82f, 0.82f, 0.86f, 1f);
                GUI.Label(new Rect(0f, Screen.height * 0.40f + big.fontSize * 1.6f, Screen.width, small.fontSize * 1.8f),
                    RemainHideSecondsText(gm), small);
            }
            catch { }
        }

        /// <summary>躲藏阶段还剩几秒（读原版两个字段，不自己算时间）。</summary>
        private static string RemainHideSecondsText(GameManager gm)
        {
            try
            {
                float dur = 10f;
                var ms = Singleton<SettingsManager>.Instance.MatchSettings;
                if (ms != null)
                {
                    switch (ms.hideAndSeekHideTime)
                    {
                        case HideAndSeekHideTime.Short: dur = 10f; break;
                        case HideAndSeekHideTime.Medium: dur = 15f; break;
                        case HideAndSeekHideTime.Long: dur = 20f; break;
                    }
                }
                var f = typeof(GameManager).GetField("hideTimer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                float hideTimer = f != null ? (float)f.GetValue(gm) : 0f;
                float left = Mathf.Max(0f, dur - hideTimer);
                return $"还剩 {Mathf.CeilToInt(left)} 秒（捉人者请勿睁眼）";
            }
            catch
            {
                return "捉人者请勿睁眼";
            }
        }

        private void OnGUI()
        {
            if (!_visible && Session?.Connected == true)
                for (int i = 0; i < Session.LocalCount; i++)
                    if (!LocalDevices.Available(i))
                        GUI.Box(new Rect(12, 12 + i * 34, 300, 32), $"本机 {i + 1} 设备断开，请按 F1 改绑");
            DrawMapWarning();
            // 躲藏阶段的灰幕：面板关着也要画（捉人者任何时候都不该看见躲藏过程）
            DrawHideSeekCurtain();
            if (!_visible)
            {
                return;
            }
            var previous = GUI.matrix;
            try
            {
                // 只在下一轮布局切换，避免点击时改变当前布局的控件数。
                if (Event.current.type == EventType.Layout)
                {
                    if (_pickerRequested && (!CanChangeCharacter() || _pickerRole != Session.Role ||
                        (_pickerSeat >= Session.LocalCount && (_pickerRoster != Session.RosterVersion ||
                         !Session.HostCpu(_pickerSeat)))))
                        _pickerRequested = false;
                    _pickerVisible = _pickerRequested;
                    if (_pickerVisible && _step == PickerStep.Hat && _hatCharacters != Session.CommonCharacters())
                        OpenHats(_pickerSeat);
                }
                if (_pickerVisible)
                {
                    DrawCharacterPicker();
                    return;
                }
                float scale = Mathf.Min(_scale, Screen.width / 490f);
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
                float height = Session.Role == NetRole.None && !_steamTab
                    ? 350f + 31f * (Session.LocalCount - 1) : 730f;
                _window.height = Mathf.Min(height, Screen.height / scale - 12f);
                _window.x = Mathf.Clamp(_window.x, 0f, Mathf.Max(0f, Screen.width / scale - _window.width));
                _window.y = Mathf.Clamp(_window.y, 0f, Screen.height / scale - _window.height);
                CharacterPickerStyles.EnsureBuilt();
                _window = GUILayout.Window(0x0F01, _window, Draw, "", CharacterPickerStyles.Panel);
            }
            catch (ExitGUIException) { throw; }
            catch (Exception ex)
            {
                _pickerRequested = false;
                Plugin.Log.LogError("[面板] 绘制失败 " + ex);
            }
            finally { GUI.matrix = previous; }
        }

        /// <summary>
        /// 用鼠标操作大厅，绕开双开的键盘焦点问题：
        /// 两个窗口只有一个收键盘，但点一下窗口就能用鼠标点按钮。
        /// </summary>
        /// <summary>
        /// 现在还能不能换角色：只在"还在菜单里、且没进比赛设置"时为真。
        /// 一旦进了比赛设置，阵容就已经按当时的角色定下来了，再改只会造成两边不一致。
        /// </summary>
        private static bool CanChangeCharacter()
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm != null && gm.gameState != GameManager.GameState.Menu)
                {
                    return false;   // 已经开局 / 过渡中
                }
                var ui = Singleton<UIManager>.Instance;
                if (ui != null)
                {
                    var cur = ui.GetCurrentMenu();
                    if (cur != null && cur.MenuID == UIMenuBase.MenuType.MatchSettings)
                    {
                        return false;   // 已经在比赛设置界面
                    }
                }
            }
            catch { }
            return true;
        }
    }
}
