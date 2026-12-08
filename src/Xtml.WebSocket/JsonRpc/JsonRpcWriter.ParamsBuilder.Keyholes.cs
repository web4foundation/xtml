using System.Buffers;
using Xtml.Runtime;
using Xtml.Templating;

namespace Xtml.WebSocket.JsonRpc;

internal ref partial struct JsonRpcWriter
{
    private static void WriteRawKey(Batch batch, byte[] key)
    {
        batch.Utf8Json.Flush();
        key.CopyTo(batch.Buffer.GetSpan(key.Length));
        batch.Buffer.Advance(key.Length);
    }

    public ref partial struct ParamsBuilder
    {
        public ParamsBuilder Param(byte[] key)
        {
            TryStartParamsArray();

            batch.Utf8Json.WriteStringValue(key);
            return this;
        }

        public ParamsBuilder Param(in Keyhole value)
        {
            TryStartParamsArray();

            if (value.Type == KeyholeType.Boolean)
            {
                // HTML treats boolean attributes differently.  Send without quotes.
                batch.Utf8Json.WriteBooleanValue(value.Boolean);
            }
            else
            {
                batch.Utf8Json.WriteStringValueSegment("", false);
                WriteMutableKeyholeValue(in value);
                batch.Utf8Json.WriteStringValueSegment("", true);
            }

            return this;
        }

        public ParamsBuilder Param(Span<Keyhole> value)
        {
            TryStartParamsArray();

            WriteRawSequence(value);
            batch.Utf8Json.WriteStringValueSegment("", true);

            return this;
        }

        public ParamsBuilder Param(Span<Keyhole> htmlFragment, Keyhole[] snapshot, List<EventListener> eventListeners)
        {
            TryStartParamsArray();

            WriteHtml(htmlFragment, snapshot, eventListeners);
            batch.Utf8Json.WriteStringValueSegment("", true);

            return this;
        }

        public ParamsBuilder Param(ValueTuple<string, byte[]> viewTransitionName)
        {
            TryStartParamsArray();

            batch.Utf8Json.WriteStringValueSegment(viewTransitionName.Item1, false);
            WriteRawKey(batch, viewTransitionName.Item2);
            batch.Utf8Json.WriteStringValueSegment("", true);

            return this;
        }

        public ParamsBuilder Param(ValueTuple<string, int> viewTransitionName)
        {
            TryStartParamsArray();

            Span<char> strInt = stackalloc char[11]; // max int length

            batch.Utf8Json.WriteStringValueSegment(viewTransitionName.Item1, false);
            if (viewTransitionName.Item2.TryFormat(strInt, out int length))
                batch.Utf8Json.WriteStringValueSegment(strInt[..length], false);
            batch.Utf8Json.WriteStringValueSegment("", true);

            return this;
        }

        private void WriteMutableKeyholeValue(in Keyhole keyhole)
        {
            // String and Boolean do not use format strings.
            switch (keyhole.Type)
            {
                case KeyholeType.String:
                    // Must use jsonWriter to write this string with the proper json encoding.
                    batch.Utf8Json.WriteStringValueSegment(keyhole.String, false);
                    return;
                case KeyholeType.Boolean:
                    batch.Utf8Json.WriteStringValueSegment(keyhole.Boolean ? "true" : "false", false);
                    return;
            }

            // All other mutable values might make use of a format string.  
            // Flush the JSON writer and switch to the raw buffer writer.
            // Use IUtf8SpanFormattable.TryFormat() to write without allocating memory.

            batch.Utf8Json.Flush();
            int length = 0;
            int sizeHint = 30;
            switch (keyhole.Type)
            {
                case KeyholeType.Integer:
                    while (!keyhole.Integer.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Long:
                    while (!keyhole.Long.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Float:
                    while (!keyhole.Float.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Double:
                    while (!keyhole.Double.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Decimal:
                    while (!keyhole.Decimal.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.DateTime:
                    while (!keyhole.DateTime.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.DateOnly:
                    while (!keyhole.DateOnly.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.TimeSpan:
                    while (!keyhole.TimeSpan.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.TimeOnly:
                    while (!keyhole.TimeOnly.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Color:
                    while (!keyhole.Color.TryFormat(batch.Buffer.GetSpan(sizeHint), out length, keyhole.FormatModifier))
                        GrowSizeHint(ref sizeHint);
                    break;
                case KeyholeType.Uri:
                    // TODO: Fix memory allocation and support format string?
                    batch.Buffer.Write(keyhole.Uri!.ToString());
                    break;
            }
            batch.Buffer.Advance(length);
        }

        private static void GrowSizeHint(ref int sizeHint)
        {
            sizeHint *= 2;
            if (sizeHint > (2 << 20)) // 1MB
                throw new NotSupportedException("🛑 It seems a keyhole value with a format string needed a buffer > 1MB.  Probably misuse?  Needs investigation.");
        }

        private void WriteHtml(Span<Keyhole> keyholes, Keyhole[] snapshot, List<EventListener> eventListeners)
        {
            #if DEBUG
            var isHeaderOmitted = false;
            #endif

            for (int i = 1; i < keyholes.Length; i += 2)
            {
                ref var keyhole = ref keyholes[i];
                ref var immutable = ref keyholes[i - 1];
                var literal = immutable.StringLiteral!;

                #if DEBUG
                // This inefficient check only happens in DEBUG.  
                // It's for Hot Reload, when the whole page must change, which never happens in production.
                if (i == 1 && keyhole.Key.SequenceEqual(snapshot[1].Key))
                    isHeaderOmitted = InjectKernel(ref literal, eventListeners);
                #endif

                bool isAttribute = WriteStringLiteral(ref literal, in keyhole, out var attributeName);

                switch (keyhole.Type)
                {
                    case KeyholeType.Html:
                        WriteOpenSentinel(keyhole.Key);
                        WriteHtml(snapshot.AsSpan(keyhole.Sequence), snapshot, eventListeners);
                        WriteCloseSentinel(keyhole.Key);
                        WriteTransition(keyhole.Key, keyhole.FormatModifier);
                        break;
                    case KeyholeType.HtmlRaw:
                        WriteOpenSentinel(keyhole.Key, isAttribute);
                        WriteRawSequence(snapshot.AsSpan(keyhole.Sequence));
                        WriteCloseSentinel(keyhole.Key, isAttribute);
                        break;
                    case KeyholeType.EventListener:
                        WriteListener(keyhole.Key, keyhole.TrimModifier);
                        break;
                    case KeyholeType.Iterator:
                        int start = keyhole.Sequence.Start.Value;
                        int end = keyhole.Sequence.End.Value;
                        for (int i2 = start + 1; i2 < end; i2 += 2)
                        {
                            ref var k = ref snapshot[i2];
                            WriteOpenSentinel(k.Key);
                            WriteHtml(snapshot.AsSpan(k.Sequence), snapshot, eventListeners);
                            WriteCloseSentinel(k.Key);
                        }
                        WriteVoidSentinel(keyhole.Key);
                        break;
                    // The rest are the mutable keyhole values.  They might use format strings.
                    default:
                        if (isAttribute && keyhole.Type == KeyholeType.Boolean)
                        {
                            // Boolean attributes have no opening sentinel and their value 
                            // is written as a part of the prior string literal for the sake of performance.
                            WriteCloseSentinel(keyhole.Key, attributeName);
                        }
                        else
                        {
                            WriteOpenSentinel(keyhole.Key, isAttribute);
                            WriteMutableKeyholeValue(in keyhole);
                            WriteCloseSentinel(keyhole.Key, isAttribute);
                        }
                        break;
                }
            }

            ref var lastLiteral = ref keyholes[^1];
            batch.Utf8Json.WriteStringValueSegment(lastLiteral.StringLiteral, false);

            #if DEBUG
            if (isHeaderOmitted)
                batch.Utf8Json.WriteStringValueSegment("</body></html>", false);
            #endif
        }

        private bool WriteStringLiteral(ref string literal, in Keyhole keyhole, out ReadOnlySpan<char> attributeName)
        {
            var isAttribute = literal.EndsWith('=');
            if (!isAttribute || keyhole.Type != KeyholeType.Boolean)
            {
                batch.Utf8Json.WriteStringValueSegment(literal, false);
                attributeName = default;
                return isAttribute;
            }

            // Boolean attributes are "special".  
            // For example <input checked="false" /> means checked is true.  🤦
            // The only way to make a boolean attribute false is to omit it entirely.
            var span = literal.AsSpan();
            int indexBeforeAttribute = span.LastIndexOf(' ');
            batch.Utf8Json.WriteStringValueSegment(
                keyhole.Boolean 
                    ? span[..^1] // Writes the whole literal which includes the attribute name up to the equals sign.
                    : span[..indexBeforeAttribute], // Writes the literal but excludes the attribute name and equals sign
                false);
            attributeName = span[(indexBeforeAttribute + 1)..^1];
            return true;
        }

        private void WriteListener(byte[] key, string? trim)
        {
            batch.Utf8Json.WriteStringValueSegment("\"keyholes['", false);
            WriteRawKey(batch, key);
            if (trim == string.Empty)
            {
                batch.Utf8Json.WriteStringValueSegment("'].dispatchEvent(event)\" key:", false);
            }
            else
            {
                batch.Utf8Json.WriteStringValueSegment("'].dispatchEvent(event,'", false);
                batch.Utf8Json.WriteStringValueSegment(trim ?? "*", false);
                batch.Utf8Json.WriteStringValueSegment("')\" key:", false);
            }
            WriteRawKey(batch, key);
        }

        private void WriteRawSequence(Span<Keyhole> keyholes)
        {
            for (int i = 0; i < keyholes.Length; i++)
            {
                ref var keyhole = ref keyholes[i];

                switch (keyhole.Type)
                {
                    case KeyholeType.StringLiteral:
                        batch.Utf8Json.WriteStringValueSegment(keyhole.StringLiteral, false);
                        break;
                    // The rest are the mutable keyhole values.  They might use format strings.
                    default:
                        WriteMutableKeyholeValue(in keyhole);
                        break;
                }
            }
        }

        private void WriteOpenSentinel(byte[] key, bool isAttribute = false)
        {
            if (isAttribute)
            {
                batch.Utf8Json.WriteStringValueSegment("\"", false);
            }
            else
            {
                batch.Utf8Json.WriteStringValueSegment("<!--key:", false);
                WriteRawKey(batch, key);
                batch.Utf8Json.WriteStringValueSegment("-->", false);
            }
        }

        private void WriteCloseSentinel(byte[] key, bool isAttribute = false)
        {
            if (isAttribute)
            {
                batch.Utf8Json.WriteStringValueSegment("\" key:", false);
                WriteRawKey(batch, key);
            }
            else
            {
                batch.Utf8Json.WriteStringValueSegment("<!--/key:", false);
                WriteRawKey(batch, key);
                batch.Utf8Json.WriteStringValueSegment("-->", false);
            }
        }

        private void WriteCloseSentinel(byte[] key, scoped ReadOnlySpan<char> booleanAttributeName)
        {
            // Booleans are "special" (see WriteStringLiteral).
            batch.Utf8Json.WriteStringValueSegment(" key:", false);
            WriteRawKey(batch, key);
            batch.Utf8Json.WriteStringValueSegment("=\"", false);
            batch.Utf8Json.WriteStringValueSegment(booleanAttributeName, false);
            batch.Utf8Json.WriteStringValueSegment("\"", false);
        }

        private void WriteVoidSentinel(byte[] key)
        {
            batch.Utf8Json.WriteStringValueSegment("<!--key:", false);
            WriteRawKey(batch, key);
            batch.Utf8Json.WriteStringValueSegment(" /-->", false);
        }

        private void WriteTransition(byte[] parentKey, string? transition)
        {
            if (transition is null)
                return;
            
            Span<byte> key = stackalloc byte[parentKey.Length];
            for (int i = 0; i < key.Length; i++)
                key[i] = parentKey[i] == ':' ? (byte)'-' : parentKey[i];
            
            // TODO: Many allocations below.
            string k = System.Text.Encoding.UTF8.GetString(key);
            batch.Utf8Json.WriteStringValueSegment($$"""
                <style>
                    ::view-transition-group(xtml-fwd-{{k}}, xtml-rev-{{k}}) { animation: none; }
                    ::view-transition-new(xtml-fwd-{{k}}) { width: auto; height: auto; animation: 300ms ease-in-out {{transition}}-in; }
                    ::view-transition-old(xtml-fwd-{{k}}) { width: auto; height: auto; animation: 300ms ease-in-out {{transition}}-out; }
                    ::view-transition-new(xtml-rev-{{k}}) { width: auto; height: auto; animation: 300ms ease-in-out {{transition}}-out reverse; }
                    ::view-transition-old(xtml-rev-{{k}}) { width: auto; height: auto; animation: 300ms ease-in-out {{transition}}-in reverse; }
                </style>
                """, false);
        }

        #if DEBUG
        private bool InjectKernel(ref string literal, List<EventListener> eventListeners)
        {
            // NOTE! This only ever runs in DEBUG mode.

            int headIndex = literal.IndexOf("<head>", StringComparison.Ordinal);
            bool isHeadOmitted = headIndex < 0;
            headIndex += 6;

            batch.Utf8Json.WriteStringValueSegment(
                isHeadOmitted 
                    ? "<!doctype html><html><head>" 
                    : literal[..headIndex], 
                false);
            
            batch.Utf8Json.WriteStringValueSegment("""

                    <!-- Injected by XTML -->
                    <script src="/_app/websocket/ui.js" defer></script>
                    <link href="/_app/base/ui.css" rel="stylesheet" />
                    <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no" />
                    <meta charset="UTF-8">

            """, false);

            // Write event handlers set on window or document
            var listeners = eventListeners;
            if (listeners?.Count > 0)
            {
                batch.Utf8Json.WriteStringValueSegment("\n\n<script>\n", false);

                foreach (var listener in listeners)
                    batch.Utf8Json.WriteStringValueSegment($"  {listener.Html ?? ""}\n", false);

                batch.Utf8Json.WriteStringValueSegment("</script>\n\n", false);
            }

            if (isHeadOmitted)
                batch.Utf8Json.WriteStringValueSegment("</head><body>", false);
            else
                literal = literal[headIndex..];

            return isHeadOmitted;
        }
        #endif
    }
}