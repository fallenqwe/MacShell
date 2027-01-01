// The part of the settings window for Google Calendar. The address is typed into a field that shows dots, and is stored encrypted.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MacShell
{
    public partial class SettingsWindow
    {
        Border calendarHost;
        // The settings of Google Calendar in the browser: from there it is the own calendar and "Integrate calendar". The page of one calendar has its
        // identifier in the address, which is not known before the link is.
        internal const string GoogleSettings = "https://calendar.google.com/calendar/r/settings"; internal static Action<string> Browse = url => MenuBarModule.Launch(url);
        // From "Connect" in the notification centre: the field is here, the browser comes to the front with the place where the link is.
        internal void ShowCalendar()
        {
            Show(1); Action go = delegate { Dispatcher.BeginInvoke(new Action(delegate { if (shown == 1 && calendarHost != null) calendarHost.BringIntoView(); if (CalendarLinks.Load().Count == 0) Browse(GoogleSettings); }), System.Windows.Threading.DispatcherPriority.Loaded); };
            if (IsLoaded) go(); else Loaded += delegate { go(); };
        }
        FrameworkElement CalendarRow()
        {
            var host = calendarHost = new Border(); string said = ""; bool bad = false, busy = false;
            Action paint = null; paint = delegate
            {
                var links = CalendarLinks.Load(); var p = new StackPanel { Margin = new Thickness(14, 11, 14, 13) }; p.Children.Add(Words("Google Календарь", "События видны в центре уведомлений: точки под днями и список на выбранный день."));
                foreach (var link in links)
                {
                    var l = link; var row = new DockPanel { Margin = new Thickness(0, 9, 0, 0) }; string name = l.Name.Length > 0 ? l.Name : "Календарь";
                    var off = Flat(Label("Убрать", 12, Theme.Text), Push, new Thickness(10, 3, 10, 3), 5, "Убрать календарь " + name, delegate { if (busy) return; Store(l, true, ref said, ref bad); if (!bad) said = "Календарь убран."; paint(); }); DockPanel.SetDock(off, Dock.Right); row.Children.Add(off);
                    var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = CalendarView.Colour(links.IndexOf(l)), Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(dot);
                    var t = Label(name, 13, Theme.Text); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TipWhenTrimmed = true; t.Margin = new Thickness(0, 0, 12, 0); row.Children.Add(t); p.Children.Add(row);
                }
                if (links.Count < CalendarLinks.Most)
                {
                    var how = Label("Кнопка «Взять ссылку» откроет настройки Google Календаря. Нажмите там слева на название своего календаря, найдите раздел «Интеграция календаря», скопируйте «Закрытый адрес в формате iCal» и вставьте сюда.", 12, Theme.SubText); how.Margin = new Thickness(0, 10, 0, 8); p.Children.Add(how);
                    var line = new WrapPanel(); var box = new PasswordBox { Width = 190, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), Background = Push, Foreground = Theme.Text, CaretBrush = Theme.Text, BorderBrush = Theme.Stroke, BorderThickness = new Thickness(1), MaxLength = 1000, VerticalContentAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(box, "Закрытый адрес в формате iCal"); line.Children.Add(box);
                    var note = Label(said, 12, bad ? (Brush)Theme.ErrorText : Theme.SubText);
                    Action add = async delegate
                    {
                        if (busy) return; string url = CalendarLinks.Check(box.Password); bad = true;
                        if (box.Password.Trim() == "") { bad = false; note.Text = said = "Скопируйте ссылку в Google и вставьте её сюда."; note.Foreground = Theme.SubText; Browse(GoogleSettings); return; } if (url == null) said = "Это не закрытый адрес Google в формате iCal. Он начинается с https://calendar.google.com/calendar/ical/ и заканчивается на .ics"; else if (CalendarLinks.Load().Any(x => x.Url == url)) said = "Этот календарь уже подключён.";
                        else
                        {
                            busy = true; note.Text = "Проверяю…"; note.Foreground = Theme.SubText; box.IsEnabled = false;
                            try
                            {
                                var c = await System.Threading.Tasks.Task.Run(() => CalendarLinks.Get(url)); Store(new CalendarLink { Url = url, Name = c.Name }, false, ref said, ref bad); if (!bad) said = "Подключено.";
                            }
                            catch (CalendarException e) { said = e.Message; }
                            catch (Exception e) { Log.Write("calendar: " + e.GetType().Name); said = "Не удалось прочитать календарь."; }
                            busy = false; box.IsEnabled = true;
                        }
                        if (bad) { note.Text = said; note.Foreground = Theme.ErrorText; } else paint(); // a wrong address stays in the field
                    };
                    box.KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; add(); } };
                    var ok = Flat(Label("Подключить", 13, Theme.Text), Push, new Thickness(14, 5, 14, 5), 6, "Подключить календарь", delegate { add(); }); ok.Margin = new Thickness(8, 0, 0, 0); line.Children.Add(ok);
                    var page = Flat(Label("Взять ссылку", 13, Theme.Text), Push, new Thickness(14, 5, 14, 5), 6, "Открыть настройки Google Календаря", delegate { Browse(GoogleSettings); }); page.Margin = new Thickness(8, 0, 0, 0); line.Children.Add(page);
                    p.Children.Add(line); note.Margin = new Thickness(0, 7, 0, 0); p.Children.Add(note);
                }
                var safe = Label("По этой ссылке виден весь календарь, поэтому никому её не отправляйте. MacShell хранит её зашифрованной на этом компьютере и обращается по ней только к Google.", 12, Theme.SubText); safe.Margin = new Thickness(0, 7, 0, 0); p.Children.Add(safe);
                if (links.Count > 0)
                {
                    p.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 11, 0, 10) }); var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                    g.Children.Add(Words("Напоминать о событиях", "Если у события в Google есть своё напоминание, действует оно.")); string[] names = { "Не напоминать", "В момент начала", "За 5 минут", "За 10 минут", "За 15 минут", "За 30 минут", "За час" };
                    var pick = Choice(names, Array.IndexOf(Config.Reminds, config.CalendarRemind), "Напоминать о событиях", delegate (int i) { Change(c => c.CalendarRemind = Config.Reminds[i]); paint(); }); pick.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(pick, 1); g.Children.Add(pick); p.Children.Add(g);
                }
                host.Child = p;
            };
            paint(); return host;
        }
        void Store(CalendarLink link, bool remove, ref string said, ref bool bad)
        {
            try { CalendarLinks.Edit(link, remove); bad = false; signal(); } catch (Exception e) { Log.Write("calendar: not saved: " + e.GetType().Name); bad = true; said = "Не получилось сохранить."; }
        }
    }
}
