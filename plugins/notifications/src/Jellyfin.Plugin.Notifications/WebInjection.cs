using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using AccountHub.Notifications;

namespace Jellyfin.Plugin.Notifications;

public sealed class WebInjection:IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)=>app=>{
        // Jellyfin's native socket middleware consumes upgrades before MVC and
        // requires its own URL/session token. Intercept only this grant-bound
        // endpoint; native authorization is rechecked by LiveNotifications.
        app.UseWebSockets();
        app.Use(async(context,continuation)=>{
            if(HttpMethods.IsGet(context.Request.Method)&&(context.Request.Path.Value??"").EndsWith("/Notifications/api/v1/notifications/live",StringComparison.Ordinal)&&context.WebSockets.IsWebSocketRequest){
                var services=context.RequestServices;var result=await services.GetRequiredService<LiveNotifications>().ConnectAsync(context,services.GetRequiredService<INotificationHost>(),services.GetRequiredService<NotificationStore>());
                await result.ExecuteAsync(context);return;
            }
            await continuation();
        });
        app.Use(async(context,continuation)=>{
            var path=context.Request.Path.Value??"";
            var suffix=new[]{"/web/index.html","/web/","/web"}.FirstOrDefault(s=>path.EndsWith(s,StringComparison.OrdinalIgnoreCase));
            if(!HttpMethods.IsGet(context.Request.Method)||suffix is null){await continuation();return;}
            var prefix=(context.Request.PathBase.Value??"")+path[..^suffix.Length];
            context.Request.Headers.Remove("Accept-Encoding");
            foreach(var header in new[]{"Range","If-Range","If-None-Match","If-Modified-Since"})context.Request.Headers.Remove(header);
            var original=context.Response.Body;
            using var buffer=new BoundedResponseBuffer(original,2*1024*1024); context.Response.Body=buffer;
            try{await continuation();}finally{context.Response.Body=original;}
            if(buffer.Passthrough)return;
            var bytes=buffer.ToArray();
            if(bytes.Length<=2*1024*1024 && context.Response.StatusCode==200 && context.Response.ContentType?.StartsWith("text/html",StringComparison.OrdinalIgnoreCase)==true && string.IsNullOrEmpty(context.Response.Headers.ContentEncoding))
            {
                var html=Encoding.UTF8.GetString(bytes); var end=html.LastIndexOf("</body>",StringComparison.OrdinalIgnoreCase);
                if(end>=0&&!html.Contains("data-notifications-bootstrap",StringComparison.Ordinal))
                {
                    var root=System.Net.WebUtility.HtmlEncode(prefix+"/Notifications");
                    html=html.Insert(end,$"<link rel=\"stylesheet\" href=\"{root}/assets/bell.css\"><link rel=\"stylesheet\" href=\"{root}/assets/notification-studio.css\"><script defer src=\"{root}/assets/notification-card.js\"></script><script defer data-notifications-bootstrap data-notifications-api=\"Notifications/api/v1/\" src=\"{root}/assets/bell.js\"></script>");
                    bytes=Encoding.UTF8.GetBytes(html);context.Response.ContentLength=bytes.Length;
                    context.Response.Headers.Remove("ETag");context.Response.Headers.Remove("Last-Modified");context.Response.Headers.CacheControl="no-store";
                }
            }
            await original.WriteAsync(bytes,context.RequestAborted);
        });next(app);
    };
    // Once the cap is crossed, flush the buffered prefix and stream the rest
    // unchanged. Never buffer an arbitrarily large native Web response.
    private sealed class BoundedResponseBuffer(Stream destination,int limit):Stream
    {
        private readonly MemoryStream buffer=new();
        public bool Passthrough { get; private set; }
        public byte[] ToArray()=>buffer.ToArray();
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){if(Passthrough)destination.Flush();}
        public override Task FlushAsync(CancellationToken ct)=>Passthrough?destination.FlushAsync(ct):Task.CompletedTask;
        public override void Write(byte[] bytes,int offset,int count){
            if(!Passthrough&&buffer.Length+count>limit){Passthrough=true;buffer.Position=0;buffer.CopyTo(destination);buffer.SetLength(0);}
            if(Passthrough)destination.Write(bytes,offset,count);else buffer.Write(bytes,offset,count);
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken ct=default){
            if(!Passthrough&&buffer.Length+bytes.Length>limit){Passthrough=true;buffer.Position=0;await buffer.CopyToAsync(destination,ct);buffer.SetLength(0);}
            if(Passthrough)await destination.WriteAsync(bytes,ct);else await buffer.WriteAsync(bytes,ct);
        }
        public override Task WriteAsync(byte[] bytes,int offset,int count,CancellationToken ct)=>WriteAsync(bytes.AsMemory(offset,count),ct).AsTask();
        public override int Read(byte[] bytes,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing)buffer.Dispose();base.Dispose(disposing);}
    }
}
