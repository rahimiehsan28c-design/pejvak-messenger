using System;
using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;

namespace Hallway
{
    /// Keeps programs that listen to accessibility events (remote desktop tools, text input, screen readers…) from
    /// freezing the window. While any program listens for "property changed" or "structure changed", WPF compares every
    /// accessible element after each layout pass and waits for that program at every difference; with a slow listener
    /// one click on a chat took seconds. WPF has no setting for this, so its table of wanted events is replaced by one
    /// that leaves out those two. The window can still be read by screen readers, and focus, selection and click events
    /// are still sent.
    static class QuietAutomation
    {
        public static void Install()
        {
            try
            {
                var map = typeof(UIElement).Assembly.GetType("MS.Internal.Automation.EventMap");
                var field = map == null ? null : map.GetField("_eventsTable", BindingFlags.NonPublic | BindingFlags.Static);
                if (field == null || field.FieldType != typeof(Hashtable)) { Log.Write("accessibility events: this WPF version is different, left as they are"); return; }
                if (field.GetValue(null) is Table) return;
                var table = new Table(map.GetMethod("NotifySources", BindingFlags.NonPublic | BindingFlags.Static), Dispatcher.CurrentDispatcher);
                var before = field.GetValue(null) as Hashtable;
                if (before != null) foreach (DictionaryEntry e in before) table[e.Key] = e.Value;
                field.SetValue(null, table);
            }
            catch (Exception ex) { Log.Write("accessibility events: " + ex.Message); }
        }

        sealed class Table : Hashtable
        {
            const int StructureChanged = 20002, PropertyChanged = 20004; // Windows' numbers for them (UIA_…EventId)
            readonly MethodInfo notifySources;
            readonly Dispatcher dispatcher;
            bool notified;

            public Table(MethodInfo notifySources, Dispatcher dispatcher)
            {
                this.notifySources = notifySources;
                this.dispatcher = dispatcher;
            }

            /// Never 0: WPF throws an empty table away and makes an ordinary one next time.
            public override int Count { get { return base.Count + 1; } }

            public override object this[object key]
            {
                get { return base[key]; }
                set
                {
                    if (key is int && ((int)key == StructureChanged || (int)key == PropertyChanged)) return;
                    base[key] = value;
                    // WPF does this itself when it makes the table for the first listener.
                    if (notified || notifySources == null) return;
                    notified = true;
                    dispatcher.BeginInvoke(new Action(() => { try { notifySources.Invoke(null, null); } catch { } }));
                }
            }
        }
    }
}
