using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UartHost481
{
    // The caller owns and reuses HttpClient. One POST exchanges one classic CAN data frame.
    public sealed class VirtualCanClient481
    {
        [DataContract]
        private sealed class Request
        {
            [DataMember] public int version=1;
            [DataMember] public string type="can.tx";
            [DataMember] public string requestId=Guid.NewGuid().ToString("N");
            [DataMember] public string channel;
            [DataMember] public string id;
            [DataMember] public string data;
        }

        [DataContract]
        public sealed class Frame
        {
            [DataMember(Name="id")] public string Id {get; private set;}
            [DataMember(Name="data")] public string Hex {get; private set;}
        }

        [DataContract]
        private sealed class Response
        {
            [DataMember] public string requestId {get;set;}
            [DataMember] public Frame[] frames {get;set;}
        }

        private readonly HttpClient http;
        private readonly Uri endpoint;
        public VirtualCanClient481(HttpClient http,int port=51000)
        {
            this.http=http;
            endpoint=new Uri("http://127.0.0.1:"+port+"/api/v1/exchange");
        }
        // null means that the simulator returned no frame. Transport errors throw.
        public async Task<Frame> ExchangeAsync(string channel,int id,byte[] data,CancellationToken token)
        {
            if(id<0 || id>0x7ff) throw new ArgumentOutOfRangeException(nameof(id));
            if(data==null || data.Length>8) throw new ArgumentException("0 to 8 bytes required.");
            var req=new Request {channel=channel,id="0x"+id.ToString("X3"),data=BitConverter.ToString(data).Replace("-","")};
            using(var buffer=new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(Request)).WriteObject(buffer,req);
                using(var content=new ByteArrayContent(buffer.ToArray()))
                {
                    content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
                    using(var response=await http.PostAsync(endpoint,content,token).ConfigureAwait(false))
                    {
                        if(!response.IsSuccessStatusCode) throw new HttpRequestException(
                            response.StatusCode+" "+await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                        using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            var message=(Response)new DataContractJsonSerializer(typeof(Response)).ReadObject(stream);
                            if(message.requestId!=req.requestId || message.frames==null || message.frames.Length>1)
                                throw new InvalidDataException("Unexpected CAN response.");
                            return message.frames.Length==0?null:message.frames[0];
                        }
                    }
                }
            }
        }
    }
}
