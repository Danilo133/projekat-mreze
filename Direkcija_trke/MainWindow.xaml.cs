using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace Direkcija_trke
{
    public class NajbrziKrugItem
    {
        public int Pozicija { get; set; }
        public string Auto { get; set; } = "";
        public string Status { get; set; } = "U garaži";
        public string NajboljeVreme { get; set; } = "---";
        public int Krugova { get; set; }
    }

    public partial class MainWindow : Window
    {
        private const int PORT = 5000;
        private readonly object _lock = new object();
        private int _sledeciTrkackiBroj = 1;

        private readonly Dictionary<string, List<double>> _vremenaPoKrugovima = new Dictionary<string, List<double>>();
        private readonly Dictionary<string, bool> _statusNaStazi = new Dictionary<string, bool>();
        private readonly Dictionary<Socket, StringBuilder> _baferi = new Dictionary<Socket, StringBuilder>();
        private readonly List<Socket> _klijenti = new List<Socket>();

        private readonly ObservableCollection<string> _naStazi = new ObservableCollection<string>();
        private readonly ObservableCollection<NajbrziKrugItem> _tabela = new ObservableCollection<NajbrziKrugItem>();

        private Socket _listenSocket;
        private volatile bool _running = true;

        public MainWindow()
        {
            InitializeComponent();
            ListNaStazi.ItemsSource = _naStazi;
            GridNajbrzi.ItemsSource = _tabela;

            Task.Run(() => PokreniServer());
        }

        private void Log(string msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ListLog.Items.Insert(0, string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg));
                if (ListLog.Items.Count > 200)
                {
                    ListLog.Items.RemoveAt(ListLog.Items.Count - 1);
                }
            }));
        }

        private void PokreniServer()
        {
            try
            {
                _listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _listenSocket.Bind(new IPEndPoint(IPAddress.Any, PORT));
                _listenSocket.Listen(10);
                _listenSocket.Blocking = false;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtStatus.Text = "TCP server aktivan na " + _listenSocket.LocalEndPoint;
                }));
                Log("Server otvoren na " + _listenSocket.LocalEndPoint);

                while (_running)
                {
                    List<Socket> checkRead = new List<Socket> { _listenSocket };
                    lock (_lock)
                    {
                        checkRead.AddRange(_klijenti);
                    }

                    try
                    {
                        Socket.Select(checkRead, null, null, 200000);
                    }
                    catch (SocketException)
                    {
                        if (!_running) break;
                        continue;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    foreach (Socket sock in checkRead)
                    {
                        if (sock == _listenSocket)
                        {
                            try
                            {
                                while (true)
                                {
                                    Socket novi = _listenSocket.Accept();
                                    novi.Blocking = false;
                                    lock (_lock)
                                    {
                                        _klijenti.Add(novi);
                                        _baferi[novi] = new StringBuilder();
                                    }
                                    Log("Novi automobil povezan: " + novi.RemoteEndPoint);
                                }
                            }
                            catch (SocketException ex)
                            {
                                if (ex.SocketErrorCode != SocketError.WouldBlock)
                                {
                                    Log("Greška pri prihvatanju konekcije: " + ex.Message);
                                }
                            }
                        }
                        else
                        {
                            try
                            {
                                byte[] buffer = new byte[1024];
                                int bytesRead = sock.Receive(buffer);
                                if (bytesRead <= 0)
                                {
                                    ZatvoriKlijenta(sock);
                                    continue;
                                }

                                string chunk = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                                List<string> kompletnePoruke = new List<string>();

                                lock (_lock)
                                {
                                    StringBuilder sb;
                                    if (!_baferi.TryGetValue(sock, out sb))
                                    {
                                        sb = new StringBuilder();
                                        _baferi[sock] = sb;
                                    }

                                    sb.Append(chunk);
                                    string sadrzaj = sb.ToString();
                                    int idx;
                                    while ((idx = sadrzaj.IndexOf('\n')) >= 0)
                                    {
                                        string linija = sadrzaj.Substring(0, idx).Trim();
                                        if (!string.IsNullOrEmpty(linija))
                                        {
                                            kompletnePoruke.Add(linija);
                                        }
                                        sadrzaj = sadrzaj.Substring(idx + 1);
                                    }

                                    sb.Clear();
                                    sb.Append(sadrzaj);
                                }

                                foreach (string msg in kompletnePoruke)
                                {
                                    ObradiPoruku(sock, msg);
                                }
                            }
                            catch (SocketException ex)
                            {
                                if (ex.SocketErrorCode != SocketError.WouldBlock)
                                {
                                    ZatvoriKlijenta(sock);
                                }
                            }
                            catch (ObjectDisposedException)
                            {
                                ZatvoriKlijenta(sock);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    Log("Kritična greška servera: " + ex.Message);
                }
            }
        }

        private void ObradiPoruku(Socket klijent, string msg)
        {
            string[] delovi = msg.Split('|');
            for (int i = 0; i < delovi.Length; i++)
            {
                delovi[i] = delovi[i].Trim();
            }

            if (delovi.Length == 0)
                return;

            if (delovi[0] == "START" && delovi.Length >= 2)
            {
                string proizvodjac = delovi[1];
                int broj;
                string kljuc;

                lock (_lock)
                {
                    broj = _sledeciTrkackiBroj++;
                    kljuc = broj + " " + proizvodjac;

                    if (!_vremenaPoKrugovima.ContainsKey(kljuc))
                        _vremenaPoKrugovima[kljuc] = new List<double>();

                    _statusNaStazi[kljuc] = true;
                }

                OsveziListuNaStazi();
                OsveziTabelu();

                if (!PosaljiPoruku(klijent, "BROJ|" + broj + "\n"))
                    return;

                Log("Izašao na stazu: " + kljuc);
            }
            else if (delovi[0] == "KRUG" && delovi.Length >= 4)
            {
                string kljuc = delovi[1] + " " + delovi[2];
                double vreme;
                if (double.TryParse(delovi[3], NumberStyles.Float, CultureInfo.InvariantCulture, out vreme) && vreme > 0)
                {
                    lock (_lock)
                    {
                        if (!_vremenaPoKrugovima.ContainsKey(kljuc))
                            _vremenaPoKrugovima[kljuc] = new List<double>();

                        _vremenaPoKrugovima[kljuc].Add(vreme);
                        _statusNaStazi[kljuc] = true;
                    }

                    OsveziListuNaStazi();
                    OsveziTabelu();
                    Log(string.Format("Krug: {0} -> {1:F3} s", kljuc, vreme));
                }
            }
            else if (delovi[0] == "GARAZA" && delovi.Length >= 3)
            {
                string kljuc = delovi[1] + " " + delovi[2];
                lock (_lock)
                {
                    _statusNaStazi[kljuc] = false;
                }

                OsveziListuNaStazi();
                OsveziTabelu();
                Log(kljuc + " se vratio u garažu.");
            }
        }

        private bool PosaljiPoruku(Socket klijent, string poruka)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(poruka);
                klijent.Send(data);
                return true;
            }
            catch (SocketException)
            {
                ZatvoriKlijenta(klijent);
                return false;
            }
            catch (ObjectDisposedException)
            {
                ZatvoriKlijenta(klijent);
                return false;
            }
        }

        private void OsveziListuNaStazi()
        {
            List<string> aktivni;
            lock (_lock)
            {
                aktivni = _statusNaStazi
                    .Where(x => x.Value)
                    .Select(x => x.Key)
                    .OrderBy(x => x)
                    .ToList();
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _naStazi.Clear();
                foreach (string auto in aktivni)
                {
                    _naStazi.Add(auto);
                }
            }));
        }

        private void OsveziTabelu()
        {
            List<NajbrziKrugItem> sortirano;
            lock (_lock)
            {
                sortirano = _vremenaPoKrugovima
                    .Select(x => new
                    {
                        Auto = x.Key,
                        Naj = x.Value.Count > 0 ? x.Value.Min() : double.MaxValue,
                        Krugova = x.Value.Count,
                        Status = (_statusNaStazi.ContainsKey(x.Key) && _statusNaStazi[x.Key]) ? "Na stazi" : "U garaži"
                    })
                    .OrderBy(x => x.Naj)
                    .ThenBy(x => x.Auto)
                    .Select((x, idx) => new NajbrziKrugItem
                    {
                        Pozicija = idx + 1,
                        Auto = x.Auto,
                        Status = x.Status,
                        NajboljeVreme = x.Naj < double.MaxValue ? x.Naj.ToString("F3") : "---",
                        Krugova = x.Krugova
                    })
                    .ToList();
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _tabela.Clear();
                foreach (NajbrziKrugItem item in sortirano)
                {
                    _tabela.Add(item);
                }
            }));
        }

        private void ZatvoriKlijenta(Socket sock)
        {
            string ep = null;
            lock (_lock)
            {
                if (!_klijenti.Remove(sock))
                    return;

                _baferi.Remove(sock);
                try { ep = sock.RemoteEndPoint != null ? sock.RemoteEndPoint.ToString() : null; } catch { }
            }

            if (ep != null)
            {
                Log("Prekinuta veza: " + ep);
            }

            try { sock.Shutdown(SocketShutdown.Both); } catch { }
            try { sock.Close(); } catch { }
        }

        protected override void OnClosed(EventArgs e)
        {
            _running = false;

            List<Socket> zaZatvaranje;
            lock (_lock)
            {
                zaZatvaranje = _klijenti.ToList();
                _klijenti.Clear();
                _baferi.Clear();
            }

            foreach (Socket sock in zaZatvaranje)
            {
                try { sock.Shutdown(SocketShutdown.Both); } catch { }
                try { sock.Close(); } catch { }
            }

            if (_listenSocket != null)
            {
                try { _listenSocket.Close(); } catch { }
            }

            base.OnClosed(e);
        }
    }
}