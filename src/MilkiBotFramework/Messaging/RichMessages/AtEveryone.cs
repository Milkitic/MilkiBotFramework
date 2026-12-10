namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 表示 @全体成员 富文本元素。
/// </summary>
public class AtEveryone : IRichMessage
{
    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult("@全体成员");
    public override string ToString() => "[@全体成员]";
}
