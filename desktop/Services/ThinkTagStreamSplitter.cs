using System.Text;

namespace LocalAIHub.Services;

/// <summary>
/// Streaming parser that splits inline &lt;think&gt;...&lt;/think&gt; blocks out of model output tokens
/// even when tag boundaries are split across multiple SSE chunks.
/// </summary>
public sealed class ThinkTagStreamSplitter
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _pending = new();
    private bool _inThink;

    public (string ThinkChunk, string AnswerChunk) Push(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return ("", "");
        _pending.Append(chunk);
        return Drain(flushAll: false);
    }

    public (string ThinkChunk, string AnswerChunk) Flush() => Drain(flushAll: true);

    private (string ThinkChunk, string AnswerChunk) Drain(bool flushAll)
    {
        var thinkOut = new StringBuilder();
        var ansOut = new StringBuilder();

        while (_pending.Length > 0)
        {
            string buf = _pending.ToString();
            string targetTag = _inThink ? CloseTag : OpenTag;
            int idx = buf.IndexOf(targetTag, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                if (idx > 0)
                {
                    if (_inThink) thinkOut.Append(buf, 0, idx);
                    else ansOut.Append(buf, 0, idx);
                }
                _pending.Remove(0, idx + targetTag.Length);
                _inThink = !_inThink;
                continue;
            }

            if (flushAll)
            {
                if (_inThink) thinkOut.Append(buf);
                else ansOut.Append(buf);
                _pending.Clear();
                break;
            }

            // Keep a short tail if it could be a partial prefix of targetTag
            int keep = TrailingPrefixLength(buf, targetTag);
            int emitLen = buf.Length - keep;
            if (emitLen > 0)
            {
                if (_inThink) thinkOut.Append(buf, 0, emitLen);
                else ansOut.Append(buf, 0, emitLen);
                _pending.Remove(0, emitLen);
            }
            break;
        }

        return (thinkOut.ToString(), ansOut.ToString());
    }

    private static int TrailingPrefixLength(string text, string tag)
    {
        int maxCheck = Math.Min(text.Length, tag.Length - 1);
        for (int len = maxCheck; len >= 1; len--)
        {
            if (text.AsSpan(text.Length - len).Equals(tag.AsSpan(0, len), StringComparison.OrdinalIgnoreCase))
                return len;
        }
        return 0;
    }
}
