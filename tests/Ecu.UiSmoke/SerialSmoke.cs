using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ecu.Simulator;

internal static class SerialSmoke
{
    public static async Task Run(MainWindow owner, string[] args)
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click((Button)owner.FindName("UartButton"));
        var window=owner.OwnedWindows.OfType<UartWindow>().Single();
        window.Opacity=0;
        window.ShowInTaskbar=false;
        T Control<T>(string key) => (T)window.FindName(key);
        async Task Wait(Func<bool> done)
        {
            for(int i=0;i<100 && !done();i++) await Task.Delay(40);
            if(!done())throw new Exception(Control<TextBlock>("Status").Text);
        }
        try
        {
            Control<TextBox>("Hex").Text="5345542034320D0A";
            Click(Control<Button>("Inject"));
            if(!Control<TextBox>("Traffic").Text.Contains("OK 42"))throw new Exception("Offline SET");
            Control<TextBox>("Hex").Text="4745540D0A";
            Click(Control<Button>("Inject"));
            await Task.Delay(200);
            if(args.Length>=2)
            {
                var root=(FrameworkElement)window.Content;
                var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                bmp.Render(root);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var file=System.IO.File.Create(args[1]);
                png.Save(file);
            }
            if(args.Length!=5 || args[2]!="--virtual-pair") return;
            for(int i=0;i<3;i++)
            {
                Control<ComboBox>("Samples").SelectedIndex=i;
                Control<ComboBox>("Ports").SelectedItem=args[3];
                using var client=new SerialPort(args[4],new[]{9600,115200,19200}[i],i==2?Parity.Even:Parity.None,8,StopBits.One)
                    {ReadTimeout=2000,WriteTimeout=2000};
                client.Open();
                Click(Control<Button>("Connect"));
                await Wait(()=> Control<TextBlock>("Connection").Text.Contains("受信待機"));
                await Task.Run(() =>
                {
                    void Send(byte[] data) => client.Write(data,0,data.Length);
                    if(i==0)
                    {
                        Send("SET 7"u8.ToArray());
                        Thread.Sleep(30);
                        Send("5\r\nGET\r\n"u8.ToArray());
                    }
                    else Send(Convert.FromHexString(i==1?"AA55020303AA55010003":"0247455403"));
                    byte[] expected=i switch
                    {
                        0 => "OK 75\r\nLEVEL=75\r\n"u8.ToArray(),
                        1 => Convert.FromHexString("55AA82030355AA810303"),
                        _ => Convert.FromHexString("AA8103")
                    };
                    var actual=new byte[expected.Length];
                    for(int n=0;n<actual.Length;)n+=client.Read(actual,n,actual.Length-n);
                    if(!expected.SequenceEqual(actual))throw new Exception(Convert.ToHexString(actual));
                    Console.WriteLine($"{args[3]} ↔ {args[4]}  {Convert.ToHexString(actual)}");
                });
                Click(Control<Button>("Disconnect"));
                await Wait(()=>Control<Button>("Connect").IsEnabled);
            }
        }
        finally { window.Close(); }
    }
}
