using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Aliyun.Api.LogService.Infrastructure.Authentication;
using Aliyun.Api.LogService.Infrastructure.Protocol;
using Aliyun.Api.LogService.Infrastructure.Protocol.Http;
using Xunit;

namespace Aliyun.Api.LogService.Tests.Infrastruture.Protocol.Http
{
    public class HttpRequestMessageBuilderTests
    {
        private static String ComputeExpectedSignature(
            HttpRequestMessage msg,
            String pathAndSortedQuery,
            String contentMd5Hex,
            String contentType,
            String secret,
            Boolean useSha1 = false)
        {
            var verb = msg.Method.Method;
            var date = msg.Headers.Date?.ToString("r");
            var logHeaders = String.Join("\n", msg.Headers
                .Concat(msg.Content?.Headers ?? Enumerable.Empty<KeyValuePair<String, IEnumerable<String>>>())
                .Where(x => x.Key.StartsWith("x-log") || x.Key.StartsWith("x-acs"))
                .Select(x => new KeyValuePair<String, String>(x.Key.ToLower(), x.Value.SingleOrDefault()))
                .Where(x => !String.IsNullOrEmpty(x.Value))
                .OrderBy(x => x.Key)
                .Select(x => $"{x.Key}:{x.Value}"));

            var signSource = String.Join("\n", verb, contentMd5Hex ?? String.Empty, contentType ?? String.Empty, date, logHeaders, pathAndSortedQuery);
            var keyBytes = Encoding.UTF8.GetBytes(secret);
            var dataBytes = Encoding.UTF8.GetBytes(signSource);

            using (KeyedHashAlgorithm hasher = useSha1
                ? (KeyedHashAlgorithm) new HMACSHA1(keyBytes)
                : new HMACSHA256(keyBytes))
            {
                return Convert.ToBase64String(hasher.ComputeHash(dataBytes));
            }
        }

        [Fact]
        public void TestDefaultSignUsesHmacSha256()
        {
            var credential = new Credential("test-ak-id", "test-ak-secret");
            var msg = new HttpRequestMessageBuilder(HttpMethod.Get, "/logstores")
                .Query("size", "10")
                .Query("offset", "0")
                .Authenticate(credential)
                .Build();

            Assert.Equal("hmac-sha256", msg.Headers.GetValues(LogHeaders.SignatureMethod).Single());
            Assert.NotNull(msg.Headers.Authorization);
            Assert.Equal("LOG", msg.Headers.Authorization.Scheme);

            var expectedSig = ComputeExpectedSignature(msg, "/logstores?offset=0&size=10", String.Empty, String.Empty, credential.AccessKey);
            var sha1Sig = ComputeExpectedSignature(msg, "/logstores?offset=0&size=10", String.Empty, String.Empty, credential.AccessKey, useSha1: true);

            Assert.Equal($"{credential.AccessKeyId}:{expectedSig}", msg.Headers.Authorization.Parameter);
            Assert.NotEqual($"{credential.AccessKeyId}:{sha1Sig}", msg.Headers.Authorization.Parameter);
        }

        [Fact]
        public async System.Threading.Tasks.Task TestExplicitSignHmacSha256PostWithBodyAndStsToken()
        {
            var credential = new Credential("test-ak-id", "test-ak-secret", "test-sts-token");
            var msg = new HttpRequestMessageBuilder(HttpMethod.Post, "/logstores/test-logstore/logs")
                .Content(new { topic = "app" })
                .Serialize(SerializeType.Json)
                .Authenticate(credential)
                .Sign(SignatureType.HmacSha256)
                .Build();

            Assert.Equal("hmac-sha256", msg.Headers.GetValues(LogHeaders.SignatureMethod).Single());
            Assert.Equal("test-sts-token", msg.Headers.GetValues(LogHeaders.SecurityToken).Single());
            Assert.NotNull(msg.Content);

            var bodyBytes = await msg.Content.ReadAsByteArrayAsync();
            String md5Hex;
            using (var md5 = MD5.Create())
            {
                md5Hex = BitConverter.ToString(md5.ComputeHash(bodyBytes)).Replace("-", String.Empty);
            }

            var expectedSig = ComputeExpectedSignature(
                msg,
                "/logstores/test-logstore/logs",
                md5Hex,
                "application/json",
                credential.AccessKey);

            Assert.Equal("LOG", msg.Headers.Authorization.Scheme);
            Assert.Equal($"{credential.AccessKeyId}:{expectedSig}", msg.Headers.Authorization.Parameter);
        }

        [Fact]
        public void TestExplicitSignHmacSha1BackwardCompatibility()
        {
            var credential = new Credential("test-ak-id", "test-ak-secret");
            var msg = new HttpRequestMessageBuilder(HttpMethod.Get, "/logstores")
                .Authenticate(credential)
                .Sign(SignatureType.HmacSha1)
                .Build();

            Assert.Equal("hmac-sha1", msg.Headers.GetValues(LogHeaders.SignatureMethod).Single());
            var expectedSha1 = ComputeExpectedSignature(msg, "/logstores", String.Empty, String.Empty, credential.AccessKey, useSha1: true);
            Assert.Equal("LOG", msg.Headers.Authorization.Scheme);
            Assert.Equal($"{credential.AccessKeyId}:{expectedSha1}", msg.Headers.Authorization.Parameter);
        }
    }
}
