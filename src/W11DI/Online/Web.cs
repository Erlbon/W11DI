using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace W11DI.Online
{
    /// <summary>The web calls of the online lookup. Blocking: call them off the window's thread.</summary>
    internal static class Web
    {
        private static readonly HttpClient Client = Create();

        private static HttpClient Create()
        {
            ServicePointManager.DefaultConnectionLimit = 8;
            var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("W11DI/" + typeof(Web).Assembly.GetName().Version.ToString(3));
            return c;
        }

        public static string GetString(string url, CancellationToken ct)
        {
            return Send(() => new HttpRequestMessage(HttpMethod.Get, url), ct, c => c.ReadAsStringAsync().Result);
        }

        public static byte[] GetBytes(string url, CancellationToken ct)
        {
            return Send(() => new HttpRequestMessage(HttpMethod.Get, url), ct, c => c.ReadAsByteArrayAsync().Result);
        }

        public static string PostForm(string url, string name, string value, CancellationToken ct)
        {
            return Send(() => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { { name, value } }),
            }, ct, c => c.ReadAsStringAsync().Result);
        }

        /// <summary>The text at the address, or null when the server says there is no such file.</summary>
        public static byte[] GetBytesOrNull(string url, CancellationToken ct)
        {
            using (var r = Client.GetAsync(url, ct).GetAwaiter().GetResult())
            {
                // Lenovo and HP answer 403 as well as 404 for a model or a Windows version they do not list.
                if (r.StatusCode == HttpStatusCode.NotFound || r.StatusCode == HttpStatusCode.Forbidden) return null;
                r.EnsureSuccessStatusCode();
                return r.Content.ReadAsByteArrayAsync().Result;
            }
        }

        private static T Send<T>(Func<HttpRequestMessage> build, CancellationToken ct, Func<HttpContent, T> read)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (var q = build())
                    using (var r = Client.SendAsync(q, ct).GetAwaiter().GetResult())
                    {
                        r.EnsureSuccessStatusCode();
                        return read(r.Content);
                    }
                }
                catch (Exception ex) when (attempt == 1 && !ct.IsCancellationRequested
                                           && (ex is HttpRequestException || ex is OperationCanceledException))
                {
                    // One more try: these servers drop a connection or time out now and then.
                    ct.WaitHandle.WaitOne(1500);
                    ct.ThrowIfCancellationRequested();
                }
            }
        }

        public static void Download(string url, string file, Action<long, long> progress, CancellationToken ct)
        {
            using (var r = Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
            {
                r.EnsureSuccessStatusCode();
                long total = r.Content.Headers.ContentLength ?? 0, done = 0;
                using (var source = r.Content.ReadAsStreamAsync().Result)
                using (var target = File.Create(file))
                {
                    var buffer = new byte[1 << 16];
                    int n;
                    while ((n = source.ReadAsync(buffer, 0, buffer.Length, ct).GetAwaiter().GetResult()) > 0)
                    {
                        target.Write(buffer, 0, n);
                        done += n;
                        progress(done, total);
                    }
                }
                if (total > 0 && done != total) throw new IOException("the download stopped at " + done + " of " + total + " bytes");
            }
        }
    }
}
