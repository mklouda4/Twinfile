namespace Twinfile.Core.FileSystems;

public sealed record S3Options(string Endpoint, string AccessKey, string SecretKey, string Region = "us-east-1");
