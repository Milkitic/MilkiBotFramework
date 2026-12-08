namespace MilkiBotFramework.Platforms.QQ;

// ReSharper disable once InconsistentNaming
public class OssOptions
{
    public OssType OssType { get; set; } = OssType.Qiniu;
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string BucketName { get; set; } = "milkibotframework-qq";

    public string CustomEndpoint { get; set; } = "min.io";
    // ReSharper disable once InconsistentNaming
    public bool CustomUseSSL { get; set; } = true;

    /// <summary>
    /// 判断是否已配置有效的 OSS 凭据。
    /// </summary>
    public bool IsConfigured()
    {
        return OssType != OssType.None &&
               !string.IsNullOrWhiteSpace(AccessKey) &&
               !string.IsNullOrWhiteSpace(SecretKey) &&
               !string.IsNullOrWhiteSpace(BucketName) &&
               !string.IsNullOrWhiteSpace(CustomEndpoint);
    }
}

public enum OssType
{
    MinIO, Qiniu, None
}