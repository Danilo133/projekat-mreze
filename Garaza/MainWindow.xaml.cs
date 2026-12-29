using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Garaza
{
    public partial class MainWindow : Window
    {
        private const int TCP_PORT = 6000;


        private Socket _udpSocket;
        private readonly List<IPEndPoint> _autoUdpEndpoints = new List<IPEndPoint>();
        private readonly object _sync = new object();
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

        private void BtnPokreni_Click(object sender, RoutedEventArgs e)
        {
            double duzina;
            double osnovno;
            if (!double.TryParse(TxtDuzina.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out duzina) ||
                !double.TryParse(TxtOsnovnoVreme.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out osnovno))
            {
                MessageBox.Show("Unesi ispravne brojeve za stazu i vreme.");
                return;
            }

            BtnPokreni.IsEnabled = false;
            TxtDuzina.IsEnabled = false;
            TxtOsnovnoVreme.IsEnabled = false;

            Task.Run(() => PokreniMrezu(duzina, osnovno));
        }

        private void PokreniMrezu(double duzinaStaze, double osnovnoVreme)
        {
            Socket listenTcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            listenTcp.Bind(new IPEndPoint(IPAddress.Any, TCP_PORT));
            listenTcp.Listen(10);
            listenTcp.Blocking = false;

            _udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _udpSocket.Bind(new IPEndPoint(IPAddress.Any, UDP_PORT));
            _udpSocket.Blocking = false;

            Dispatcher.Invoke(new Action(() =>
            {
                TxtStatus.Text = string.Format("TCP: {0} | UDP: {1} — Čekam automobile...", listenTcp.LocalEndPoint, _udpSocket.LocalEndPoint);
            }));
            Log(string.Format("Otvorene utičnice TCP:{0}, UDP:{1}", TCP_PORT, UDP_PORT));

            List<Socket> klijenti = new List<Socket>();
            byte[] buf = new byte[1024];

            while (_running)
            {
                List<Socket> checkRead = new List<Socket> { listenTcp };
                lock (_sync)
                {
                    checkRead.AddRange(klijenti);
                }

                Socket.Select(checkRead, null, null, 150000);

                for (int i = 0; i < checkRead.Count; i++)
                {
                    Socket sock = checkRead[i];
                    if (sock == listenTcp)
                    {
                        try
                        {
                            Socket novi = listenTcp.Accept();
                            novi.Blocking = false;
                            lock (_sync)
                            {
                                klijenti.Add(novi);
                            }

                            string initPoruka = string.Format(
                                CultureInfo.InvariantCulture,
                                "STAZA|{0}|{1}|{2}\n",
                                duzinaStaze,
                                osnovnoVreme,
                                UDP_PORT);
                            novi.Send(Encoding.UTF8.GetBytes(initPoruka));
                            Log(string.Format("Novi automobil povezan na TCP: {0}", novi.RemoteEndPoint));
                        }
                        catch (SocketException) { }
                    }
                    else
                    {
                        try
                        {
                            int n = sock.Receive(buf);
                            if (n == 0)
                            {
                                lock (_sync) { klijenti.Remove(sock); }
                                sock.Close();
                                continue;
                            }

                            string poruka = Encoding.UTF8.GetString(buf, 0, n).Trim();
                            string[] delovi = poruka.Split('|');
                            if (delovi.Length >= 2 && delovi[0] == "AUTO_UDP")
                            {
                                int autoUdpPort = int.Parse(delovi[1], CultureInfo.InvariantCulture);
                                string proizvodjac = delovi.Length > 2 ? delovi[2] : "Automobil";
                                IPAddress ip = ((IPEndPoint)sock.RemoteEndPoint).Address;
                                IPEndPoint ep = new IPEndPoint(ip, autoUdpPort);

                                lock (_sync)
                                {
                                    _autoUdpEndpoints.Add(ep);
                                }

                                string labela = string.Format("{0} ({1})", proizvodjac, ep);
                                Dispatcher.Invoke(new Action(() =>
                                {
                                    CmbAuta.Items.Add(new ComboBoxItem { Content = labela, Tag = ep });
                                    if (CmbAuta.SelectedIndex < 0) CmbAuta.SelectedIndex = 0;

                                    BtnIzlazak.IsEnabled = true;
                                    BtnBrze.IsEnabled = true;
                                    BtnSrednje.IsEnabled = true;
                                    BtnSporije.IsEnabled = true;
                                    BtnVrati.IsEnabled = true;
                                    TxtStatus.Text = string.Format("Povezano automobila: {0}", _autoUdpEndpoints.Count);
                                }));

                                Log(string.Format("Registrovan UDP automobil: {0}", labela));
                            }
                        }
                        catch (SocketException)
                        {
                            lock (_sync) { klijenti.Remove(sock); }
                            sock.Close();
                        }
                    }
                }

                if (_udpSocket.Poll(10000, SelectMode.SelectRead))
                {
                    EndPoint posiljalac = new IPEndPoint(IPAddress.Any, 0);
                    int r = _udpSocket.ReceiveFrom(buf, ref posiljalac);
                    string msg = Encoding.UTF8.GetString(buf, 0, r);

                    if (msg.StartsWith("ALARM"))
                    {
                        Dispatcher.Invoke(new Action(() =>
                        {
                            AlarmBanner.Visibility = Visibility.Visible;
                            TxtAlarm.Text = msg;
                        }));
                    }
                    Log(msg);
                }
            }
        }

        private IPEndPoint IzabraniEndpoint()
        {
            IPEndPoint ep = null;
            Dispatcher.Invoke(new Action(() =>
            {
                ComboBoxItem item = CmbAuta.SelectedItem as ComboBoxItem;
                if (item != null) ep = item.Tag as IPEndPoint;
            }));
            return ep;
        }

        private void PosaljiUdp(string poruka)
        {
            IPEndPoint ep = IzabraniEndpoint();
            if (_udpSocket == null || ep == null) return;
            _udpSocket.SendTo(Encoding.UTF8.GetBytes(poruka), ep);
            Log(string.Format("[POSLATO UDP -> {0}] {1}", ep, poruka));
        }

        private void BtnIzlazak_Click(object sender, RoutedEventArgs e)
        {
            ComboBoxItem item = CmbGume.SelectedItem as ComboBoxItem;
            string gume = item != null ? item.Tag.ToString() : "S";
            double gorivo;
            if (!double.TryParse(TxtGorivo.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out gorivo))
                return;

            AlarmBanner.Visibility = Visibility.Collapsed;
            PosaljiUdp(string.Format(CultureInfo.InvariantCulture, "Izlazak na stazu: {0}, {1}", gume, gorivo));
        }

        private void BtnBrze_Click(object sender, RoutedEventArgs e) { PosaljiUdp("DIREKTIVA|BRZE"); }
        private void BtnSrednje_Click(object sender, RoutedEventArgs e) { PosaljiUdp("DIREKTIVA|SREDNJE"); }
        private void BtnSporije_Click(object sender, RoutedEventArgs e) { PosaljiUdp("DIREKTIVA|SPORIJE"); }
        private void BtnVrati_Click(object sender, RoutedEventArgs e) { PosaljiUdp("VRATI"); }

        protected override void OnClosed(EventArgs e)
        {
            _running = false;
            base.OnClosed(e);
        }
    }
}