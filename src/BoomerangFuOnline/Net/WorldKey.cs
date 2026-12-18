using UnityEngine;
namespace BoomerangFuOnline.Net
{
    internal static class WorldKey
    {
        // 同名兄弟只按同名项编号，避免无关装饰改变索引。
        internal static string Path(Transform node)
        {
            var key = new System.Text.StringBuilder();
            while (node != null)
            {
                var parent = node.parent;
                int index = 0;
                if (parent != null)
                    for (int i = 0; i < node.GetSiblingIndex(); i++)
                        if (parent.GetChild(i).name == node.name) index++;
                key.Insert(0, "/" + node.name + "#" + index);
                node = parent;
            }
            return key.ToString();
        }
    }
}
