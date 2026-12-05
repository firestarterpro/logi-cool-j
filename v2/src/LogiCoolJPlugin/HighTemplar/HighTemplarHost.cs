namespace Loupedeck.LogiCoolJPlugin
{
    using System;
    using System.Threading;

    using LogiCoolJ.Surface;

    // One High Templar connection per plugin: model, pipe client and page controller. Started from the plugin's Load.
    // Logs only what SafeLog produces (kind, name, id, size, latency); nothing here writes to disk except that log.
    internal sealed class HighTemplarHost : IDisposable
    {
        private readonly Timer _toastTimer;
        private Toast _shownToast;

        public HighTemplarHost(String clientVersion)
        {
            this.Model = new SurfaceModel();
            var metrics = new SurfaceMetrics();
            this.Client = new SurfaceClient(new PipeLinkFactory(PipeNames.ForCurrentUser()), this.Model, new SurfaceClientOptions
            {
                ClientVersion = clientVersion,
                Metrics = metrics,
                Log = line => PluginLog.Verbose("[HT] " + line),
            });
            this.Controller = new SurfaceController(this.Model, (name, body) => this.Client.Intent(name, body), metrics);
            this.Controller.Changed += () => this.Redraw?.Invoke();
            // Restores the centre tile when a toast's time is up.
            this._toastTimer = new Timer(_ => this.CheckToast(), null, 250, 250);
        }

        public SurfaceModel Model { get; }

        public SurfaceClient Client { get; }

        public SurfaceController Controller { get; }

        public event Action Redraw;

        public void Start()
        {
            PluginLog.Info("[HT] surface client starting");
            this.Client.Start();
        }

        private void CheckToast()
        {
            var t = this.Model.Toast;
            if (t != null && t.Until <= DateTimeOffset.UtcNow && !ReferenceEquals(t, this._shownToast))
            {
                this._shownToast = t;
                this.Redraw?.Invoke();
            }
        }

        public void Dispose()
        {
            this._toastTimer.Dispose();
            this.Client.DisposeAsync().AsTask().Wait(2000);
        }
    }
}
