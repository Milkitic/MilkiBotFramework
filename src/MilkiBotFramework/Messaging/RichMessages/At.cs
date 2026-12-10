namespace MilkiBotFramework.Messaging.RichMessages;

public class At : IRichMessage
{
    public At(string userId) => UserId = userId;
    public At(string userId, string? displayName) : this(userId) => DisplayName = displayName;

    public string UserId { get; set; }
    public string? DisplayName { get; set; }
    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult($"[At {UserId}]");
    
    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(DisplayName) ? $"[At {UserId}]" : $"@{DisplayName}";
    }
}