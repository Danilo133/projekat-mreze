using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Automobil
{
    public class KonfiguracijaAutomobila
    {
        public string Proizvodjac { get; set; }
        public double PotrosnjaGumaPoKm { get; set; }
        public double PotrosnjaGorivaPoKm { get; set; }

        public KonfiguracijaAutomobila(string proizvodjac, double gume, double gorivo)
        {
            Proizvodjac = proizvodjac;
            PotrosnjaGumaPoKm = gume;
            PotrosnjaGorivaPoKm = gorivo;
        }
    }

    public partial class MainWindow : Window
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int DIREKCIJA_PORT = 5000;
        private const int GARAZA_TCP_PORT = 6000;
        private bool _running = true;

        public MainWindow()
        {
            InitializeComponent();
        }

        private void Log(string msg)
        {
            Dispatcher.Invoke(new Action(() =>
            {
                ListLog.Items.Insert(0, string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg));
            }));
        }

        private void BtnPovezi_Click(object sender, RoutedEventArgs e)
        {
            ComboBoxItem item = CmbProizvodjac.SelectedItem as ComboBoxItem;
            string p = item != null && item.Tag != null ? item.Tag.ToString() : "Mercedes";

            KonfiguracijaAutomobila konf;
            switch (p)
            {
                case "Ferari": konf = new KonfiguracijaAutomobila("Ferari", 0.3, 0.5); break;
                case "Ford": konf = new KonfiguracijaAutomobila("Ford", 0.3, 0.7); break;
                case "Honda": konf = new KonfiguracijaAutomobila("Honda", 0.4, 0.6); break;
                default: konf = new KonfiguracijaAutomobila("Mercedes", 0.2, 0.6); break;
            }

            CmbProizvodjac.IsEnabled = false;
            BtnPovezi.IsEnabled = false;

            Task.Run(() => PokreniAutomobil(konf));
        }

        private void PokreniAutomobil(KonfiguracijaAutomobila konf)
        {
            Socket garazaTcp = null;
            Socket udpSocket = null;
            Socket direkcijaTcp = null;

            try
            {
                garazaTcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                garazaTcp.Connect(new IPEndPoint(IPAddress.Parse(SERVER_IP), GARAZA_TCP_PORT));

                udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                udpSocket.Bind(new IPEndPoint(IPAddress.Any, 0));
                udpSocket.Blocking = false;
                int mojUdpPort = ((IPEndPoint)udpSocket.LocalEndPoint).Port;

                byte[] buf = new byte[1024];
                int n = garazaTcp.Receive(buf);
                string[] staza = Encoding.UTF8.GetString(buf, 0, n).Trim().Split('|');
                double duzinaStaze = double.Parse(staza[1], CultureInfo.InvariantCulture);
                double osnovnoVreme = double.Parse(staza[2], CultureInfo.InvariantCulture);
                int garazaUdpPort = int.Parse(staza[3], CultureInfo.InvariantCulture);
                IPEndPoint garazaUdpEP = new IPEndPoint(IPAddress.Parse(SERVER_IP), garazaUdpPort);

                garazaTcp.Send(Encoding.UTF8.GetBytes(string.Format(CultureInfo.InvariantCulture, "AUTO_UDP|{0}|{1}\n", mojUdpPort, konf.Proizvodjac)));

                Dispatcher.Invoke(new Action(() =>
                {
                    TxtStatus.Text = string.Format("{0} povezan | UDP: {1}", konf.Proizvodjac, udpSocket.LocalEndPoint);
                }));
                Log(string.Format("Povezan na garažu. UDP utičnica: {0}", udpSocket.LocalEndPoint));

                int trkackiBroj = 0;
                bool naStazi = false;
                char komponenta = 'S';
                double maxDometGuma = 100.0;
                double trenutnoGumeKm = 100.0;
                double trenutnoGorivo = 0.0;
                double pocetnoGorivo = 1.0;
                int brojKruga = 0;
                string tempo = "SREDNJE";

                Stopwatch sw = new Stopwatch();
                double ciljnoVreme = 0;
                DateTime poslednjaPozicija = DateTime.MinValue;

                while (_running)
                {
                    if (udpSocket.Poll(50000, SelectMode.SelectRead))
                    {
                        EndPoint senderEP = new IPEndPoint(IPAddress.Any, 0);
                        int r = udpSocket.ReceiveFrom(buf, ref senderEP);
                        string msg = Encoding.UTF8.GetString(buf, 0, r).Trim();
                        Log("[UDP] " + msg);

                        if (msg.StartsWith("Izlazak na stazu:", StringComparison.OrdinalIgnoreCase))
                        {
                            string podaci = msg.Substring("Izlazak na stazu:".Length).Trim();
                            string[] p = podaci.Split(',');
                            if (p.Length >= 2)
                            {
                                komponenta = char.ToUpper(p[0].Trim()[0]);
                                double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out trenutnoGorivo);
                                pocetnoGorivo = Math.Max(1.0, trenutnoGorivo);

                                if (komponenta == 'M') maxDometGuma = 80.0;
                                else if (komponenta == 'T') maxDometGuma = 120.0;
                                else maxDometGuma = 100.0;

                                trenutnoGumeKm = maxDometGuma;
                                brojKruga = 1;
                                tempo = "SREDNJE";

                                if (direkcijaTcp == null)
                                {
                                    direkcijaTcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                                    direkcijaTcp.Connect(new IPEndPoint(IPAddress.Parse(SERVER_IP), DIREKCIJA_PORT));
                                }

                                direkcijaTcp.Send(Encoding.UTF8.GetBytes(string.Format("START|{0}\n", konf.Proizvodjac)));
                                int dn = direkcijaTcp.Receive(buf);
                                string[] brojDelovi = Encoding.UTF8.GetString(buf, 0, dn).Trim().Split('|');
                                if (brojDelovi.Length >= 2)
                                    trkackiBroj = int.Parse(brojDelovi[1], CultureInfo.InvariantCulture);

                                naStazi = true;
                                ciljnoVreme = IzracunajVreme(osnovnoVreme, komponenta, brojKruga, trenutnoGorivo, 1.0, tempo);
                                poslednjaPozicija = DateTime.MinValue;
                                sw.Restart();

                                Dispatcher.Invoke(new Action(() =>
                                {
                                    PbGorivo.Maximum = pocetnoGorivo;
                                    PbGorivo.Value = trenutnoGorivo;
                                    TxtGorivo.Text = string.Format("Gorivo: {0:F2} L", trenutnoGorivo);
                                    PbGume.Value = 100;
                                    TxtGume.Text = string.Format("Gume ({0}): 100.0%", komponenta);
                                    TxtKrugInfo.Text = string.Format("Status: NA STAZI (#{0}) | Krug: {1} | Tempo: {2}", trkackiBroj, brojKruga, tempo);
                                }));
                            }
                        }
                        else if (msg.StartsWith("DIREKTIVA|"))
                        {
                            string[] d = msg.Split('|');
                            if (d.Length >= 2)
                            {
                                tempo = d[1].Trim().ToUpper();
                                Dispatcher.Invoke(new Action(() =>
                                {
                                    TxtKrugInfo.Text = string.Format("Status: NA STAZI (#{0}) | Krug: {1} | Tempo: {2}", trkackiBroj, brojKruga, tempo);
                                }));
                            }
                        }
                        else if (msg == "VRATI")
                        {
                            Vrati(ref naStazi, sw, direkcijaTcp, trkackiBroj, konf.Proizvodjac, "Poziv iz garaže");
                        }
                    }

                    if (naStazi && ciljnoVreme > 0 && (DateTime.Now - poslednjaPozicija).TotalMilliseconds >= 100)
                    {
                        poslednjaPozicija = DateTime.Now;
                        double napredak = sw.Elapsed.TotalSeconds / ciljnoVreme;
                        if (napredak < 0.0) napredak = 0.0;
                        if (napredak > 1.0) napredak = 1.0;

                        if (direkcijaTcp != null)
                        {
                            string pozMsg = string.Format(
                                CultureInfo.InvariantCulture,
                                "POZ|{0}|{1}|{2:F3}\n",
                                trkackiBroj,
                                konf.Proizvodjac,
                                napredak);
                            direkcijaTcp.Send(Encoding.UTF8.GetBytes(pozMsg));
                        }
                    }

                    if (naStazi && sw.Elapsed.TotalSeconds >= ciljnoVreme)
                    {
                        sw.Stop();
                        double dodatak = tempo == "BRZE" ? 0.26 : 0.0;
                        double potGuma = duzinaStaze * (konf.PotrosnjaGumaPoKm + dodatak);
                        double potGoriva = duzinaStaze * (konf.PotrosnjaGorivaPoKm + dodatak);

                        trenutnoGumeKm = Math.Max(0, trenutnoGumeKm - potGuma);
                        trenutnoGorivo = Math.Max(0, trenutnoGorivo - potGoriva);
                        double procGuma = (trenutnoGumeKm / maxDometGuma) * 100.0;

                        Dispatcher.Invoke(new Action(() =>
                        {
                            PbGume.Value = procGuma;
                            TxtGume.Text = string.Format("Gume ({0}): {1:F1}%", komponenta, procGuma);
                            PbGorivo.Value = trenutnoGorivo;
                            TxtGorivo.Text = string.Format("Gorivo: {0:F2} L", trenutnoGorivo);
                            TxtKrugInfo.Text = string.Format("Status: NA STAZI (#{0}) | Krug: {1} ({2:F3} s) | Tempo: {3}", trkackiBroj, brojKruga, ciljnoVreme, tempo);
                        }));

                        if (direkcijaTcp != null)
                        {
                            string krugMsg = string.Format(
                                CultureInfo.InvariantCulture,
                                "KRUG|{0}|{1}|{2:F3}\n",
                                trkackiBroj,
                                konf.Proizvodjac,
                                ciljnoVreme);
                            direkcijaTcp.Send(Encoding.UTF8.GetBytes(krugMsg));
                        }

                        string telemetrija = string.Format(
                            "Auto #{0} ({1}) | Krug {2} | Gume: {3:F1}% | Gorivo: {4:F2} L",
                            trkackiBroj, konf.Proizvodjac, brojKruga, procGuma, trenutnoGorivo);
                        udpSocket.SendTo(Encoding.UTF8.GetBytes(telemetrija), garazaUdpEP);

                        double potrebnoGorivo = duzinaStaze * (konf.PotrosnjaGorivaPoKm + dodatak);
                        if (procGuma <= 15.0 || trenutnoGorivo < potrebnoGorivo)
                        {
                            string alarm = procGuma <= 15.0
                                ? string.Format("ALARM: Gume na {0:F1}%! Automatski povratak u garažu.", procGuma)
                                : string.Format("ALARM: Nedovoljno goriva ({0:F2} L)! Automatski povratak u garažu.", trenutnoGorivo);

                            udpSocket.SendTo(Encoding.UTF8.GetBytes(alarm), garazaUdpEP);
                            Log(alarm);
                            Vrati(ref naStazi, sw, direkcijaTcp, trkackiBroj, konf.Proizvodjac, "Alarm");
                            continue;
                        }

                        brojKruga++;
                        ciljnoVreme = IzracunajVreme(osnovnoVreme, komponenta, brojKruga, trenutnoGorivo, procGuma / 100.0, tempo);
                        sw.Restart();
                    }
                }
            }
            catch (SocketException ex)
            {
                Log("Greška utičnice: " + ex.Message);
            }
            finally
            {
                try { if (direkcijaTcp != null) direkcijaTcp.Close(); } catch { }
                try { if (udpSocket != null) udpSocket.Close(); } catch { }
                try { if (garazaTcp != null) garazaTcp.Close(); } catch { }
            }
        }

        private static double IzracunajVreme(double osnovno, char komp, int krug, double gorivo, double procGuma, string tempo)
        {
            double tGor = gorivo > 0 ? 1.0 / gorivo : 0.0;
            double tGume;
            if (komp == 'M') tGume = 1.2 * krug;
            else if (komp == 'T') tGume = 0.8 * krug;
            else tGume = krug;

            if (procGuma < 0.40) tGume -= 0.7;

            double vreme = osnovno - tGor - tGume;
            if (tempo == "SPORIJE") vreme += 0.17 * krug;
            return Math.Max(1.0, vreme);
        }

        private void Vrati(ref bool naStazi, Stopwatch sw, Socket dir, int broj, string proiz, string razlog)
        {
            naStazi = false;
            sw.Stop();
            if (dir != null)
                dir.Send(Encoding.UTF8.GetBytes(string.Format("GARAZA|{0}|{1}\n", broj, proiz)));

            Dispatcher.Invoke(new Action(() =>
            {
                TxtKrugInfo.Text = string.Format("Status: U garaži ({0})", razlog);
            }));
            Log(string.Format("Vraćen u garažu ({0}).", razlog));
        }

        protected override void OnClosed(EventArgs e)
        {
            _running = false;
            base.OnClosed(e);
        }
    }
}
