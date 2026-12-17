# QQ 事件接入

`AspnetcoreBotBuilder` 和 `QBotBuilder` 均可调用 `.UseQQ()`。两种接入方式共用 `QApi`、令牌缓存和插件分发器，[发送群消息](qq-group-messages.md)仍使用 HTTPS。选择一种方式，令 QQ 开放平台的事件配置与运行目录的 `appsettings.yaml` 一致，重启进程生效。

## WebSocket

```yaml
Connection:
  AppId: "应用 ID"
  ClientSecret: "应用密钥"
  IsDevelopment: true
  Mode: WebSocket
  Intents: GroupAndC2CEvent, Interaction
```

程序通过 [GET /gateway](https://bot.q.qq.com/wiki/develop/api-v2/autogen/api/gateway.get.html) 获取 WSS 地址，建立单分片连接。无需公网回调地址。宿主的其他 HTTP 路由仍可使用。设置了 `HttpOptions.ProxyUrl` 时，网关和 OpenAPI 共用代理配置。

默认订阅群和单聊事件、交互事件。若应用没有交互权限，改成 `Intents: GroupAndC2CEvent`。配置其他订阅位前，请核对[事件订阅与通知](https://bot.q.qq.com/wiki/develop/api-v2/dev-prepare/interface-framework/event-emit.html)中的权限要求。订阅范围与插件分发器支持的事件类型分别控制。

网关返回 READY 后更新机器人身份。心跳丢失或断线会自动重连，并使用原会话 ID 和最近接收的序号恢复。服务器拒绝会话时会重新鉴权。持续鉴权失败时，先检查应用密钥、环境与订阅权限。

## Webhook

```yaml
Connection:
  AppId: "应用 ID"
  ClientSecret: "应用密钥"
  IsDevelopment: true
  Mode: Webhook
  CallbackPath: /qq/callback
```

旧配置省略 `Mode` 仍使用 Webhook。回调路径默认是 `/qq/callback`，也可填写完整 URL，匹配的是转发到应用的路径。如果反向代理改写了路径，请填写改写后的路径。请将公网 HTTPS 地址配置到开放平台，并在平台选择事件。

业务回调使用时间戳和原始请求体验证 [Ed25519 签名](https://bot.q.qq.com/wiki/develop/api-v2/dev-prepare/interface-framework/sign.html)。代理需要保留原始字节及签名头。地址验证只返回签名结果，不触发插件。

## 接收与重试

- 两种方式均限制单个事件为 1 MiB。事件进入容量为 256 的内存队列后确认接收，最多并发处理 4 个事件。确认接收不保证插件执行成功，进程异常退出可能丢失队列中的事件。
- 进程内按顶层事件 ID 去重 5 分钟，最多保存 10,000 个 ID。缺少 ID 的事件逐条分发。
- Webhook 对已接收和重复事件回复 `{"op":12,"d":0}`。队列已满时返回 `{"op":12,"d":1}`。WebSocket 遇到队列已满时保留上一条已接收事件的序号并重连，等待平台补发。
