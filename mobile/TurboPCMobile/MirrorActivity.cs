using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace TurboPCMobile;

[Activity(Label = "Pantalla del PC", Theme = "@android:style/Theme.Material.NoActionBar")]
public sealed class MirrorActivity : Activity
{
    private readonly PcClient _client = new PcClient();
    private ImageView _image = null!;
    private TextView _status = null!;
    private Handler _handler = null!;
    private Action? _loop;
    private bool _running;
    private bool _fetching;
    private string _url = "";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _url = Intent?.GetStringExtra("pc_url") ?? "";
        _handler = new Handler(Looper.MainLooper!);

        var root = new FrameLayout(this);
        root.SetBackgroundColor(Color.Black);

        _image = new ImageView(this);
        _image.SetScaleType(ImageView.ScaleType.FitCenter);
        _image.LayoutParameters = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent);
        root.AddView(_image);

        _status = new TextView(this) { Text = "Conectando con el PC…" };
        _status.SetTextColor(Color.White);
        _status.TextSize = 13f;
        _status.SetPadding(28, 28, 28, 28);
        var statusParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Top | GravityFlags.Left
        };
        root.AddView(_status, statusParams);

        SetContentView(root);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _running = true;
        StartLoop();
    }

    protected override void OnPause()
    {
        _running = false;
        StopLoop();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        StopLoop();
        base.OnDestroy();
    }

    private void StartLoop()
    {
        if (_loop is not null)
        {
            return;
        }

        _loop = () =>
        {
            if (!_running)
            {
                return;
            }

            _ = FetchOnce();
            _handler.PostDelayed(_loop!, 350);
        };

        _handler.Post(_loop);
    }

    private void StopLoop()
    {
        if (_loop is not null)
        {
            _handler.RemoveCallbacks(_loop);
        }

        _loop = null;
    }

    private async Task FetchOnce()
    {
        if (_fetching)
        {
            return;
        }

        _fetching = true;

        try
        {
            byte[] bytes = await _client.GetFrameAsync(_url).ConfigureAwait(false);
            if (!_running)
            {
                return;
            }

            var bitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
            if (bitmap is null)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                _image.SetImageBitmap(bitmap);
                _status.Text = "Pantalla del PC";
            });
        }
        catch (Exception ex)
        {
            if (_running)
            {
                RunOnUiThread(() => _status.Text = "Sin conexión: " + ex.Message);
            }
        }
        finally
        {
            _fetching = false;
        }
    }
}
