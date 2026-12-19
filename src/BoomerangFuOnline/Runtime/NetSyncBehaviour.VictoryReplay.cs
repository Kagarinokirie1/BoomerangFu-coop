using System.Collections;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 原版 UIMenuRoundEnd.UIResponse_Continue 会把最后一帧交给胜利页。
        // 客机禁止自行继续，所以正常通知和延迟补推都在此处完成交接。
        private void PushClientVictory(UIManager ui, UIMenuBase menu)
        {
            var scores = ui.GetCurrentMenu() as UIMenuRoundEnd;
            var current = scores && scores.replayScreen ? scores.replayScreen.texture : null;
            if (scores) ui.PopMenu();
            ui.PushMenu(menu);
            // 背景失败不能重走 EndMatch，否则会再次结算奖励。
            try
            {
                // Init 已完成本地排名。原版颁奖协程稍后才会读取每人前三项。
                VictoryAwards.Apply(Singleton<GameManager>.Instance, _victoryAwards);
                if (!(menu is UIMenuMatchEnd end) || !end.replayScreen) return;
                var gm = Singleton<GameManager>.Instance;
                var recorder = gm.gifRecorder?.recorder;
                bool enabled = Singleton<SettingsManager>.Instance.GameOptions.recordReplays;
                // 只复制纹理引用，不取走 GIF 保存或下一局录制需要的帧。
                var frames = enabled && recorder ? recorder.m_Frames?.ToArray() : null;
                int count = frames?.Length ?? 0;
                int start = count > 0 ? System.Array.IndexOf(frames, current as RenderTexture) : -1;
                if (start < 0) start = 0;
                var first = count > 0 ? frames[start] : current;
                if (first is RenderTexture rt && !rt.IsCreated()) first = null;
                end.SetBackgroundTexture(first);
                Plugin.Log.LogInfo($"[胜利回放] 回合={Session.LoadedRound} 录制={enabled} 帧数={count} 起点={start} 背景={first != null}");
                if (count > 1 && first)
                    StartCoroutine(PlayVictoryReplay(ui, end, frames, start, Mathf.Max(1, recorder.m_FramePerSecond),
                        Session.Generation, Session.LoadedRound));
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[胜利回放] 背景交接失败：" + ex.Message);
            }
            finally
            {
                if (scores) scores.StopReplay();
            }
        }

        private IEnumerator PlayVictoryReplay(UIManager ui, UIMenuMatchEnd end, RenderTexture[] frames,
            int start, int fps, int generation, int round)
        {
            var screen = end.replayScreen;
            float elapsed = 0;
            int index = start;
            yield return null;
            while (_matchEnded && Session?.Role == NetRole.Client && Session.Connected &&
                Session.Generation == generation && Session.LoadedRound == round && ui && end &&
                screen && ui.IsMenu(end) && screen.texture == frames[index])
            {
                if (ui.GetCurrentMenu() != end) { yield return null; continue; }
                elapsed += Time.unscaledDeltaTime;
                int next = (start + (int)(elapsed * fps)) % frames.Length;
                if (next != index)
                {
                    if (!frames[next] || !frames[next].IsCreated()) break;
                    index = next;
                    screen.texture = frames[next];
                }
                yield return null;
            }
        }
    }
}
