# 图像与视频生成预设及自定义 JSON 接口

本文面向在 Oak 中配置图像或视频生成的最终用户。所有配置都在“AI 设置 → 图像和视频生成”或助手的“生成设置”中完成，不需要编写或运行 Python 等脚本。

## 界面位置

- 打开 AI 助手的 **生成** 面板，或 AI 偏好设置中的 **图像和视频生成**。
- 图像与视频分别配置，可以一个用本机 ComfyUI、另一个用云端服务。
- API 密钥单独保存在本机配置文件 `generation-settings.json` 中，不要写进模板或提交到项目。
- 自定义接口的模板框支持直接粘贴 JSON；点击 **重置示例** 可恢复对应当前类型（图像或视频）的默认示例。

## 新内置预设

选择预设后，根地址和默认模型会自动填入；更改服务商或地址会清空已填写的密钥，需要重新输入。模型、尺寸、时长和参考图需符合所选模型的能力。

### Runway

- 默认根地址：`https://api.dev.runwayml.com/v1`
- 默认模型：视频 `gen4.5`，图像 `gen4_image`
- 视频无参考图时请求 `text_to_video`，有参考图时请求 `image_to_video`；图像请求 `text_to_image`。
- 自动附带版本请求头 `X-Runway-Version: 2024-11-06`；宽高比以 `宽:高` 形式传入；任务通过 `tasks/{{id}}` 轮询，成功状态为 `SUCCEEDED`。

### Replicate

- 默认根地址：`https://api.replicate.com/v1`
- 默认模型：视频 `kwaivgi/kling-v2.1-master`，图像 `black-forest-labs/flux-schnell`
- 模型必须写成 `所有者/模型名`（例如 `owner/name`），会用于请求路径 `models/{模型}/predictions`。
- 输入字段使用 `prompt`、`aspect_ratio`，视频附加 `duration`，参考图对应 `start_image`（视频）或 `image`（图像）。
- `black-forest-labs/flux-schnell` 不接受参考图；选择参考图时请改用支持图像输入的模型。
- 通过 `predictions/{{id}}` 轮询，成功状态为 `succeeded`。

### Black Forest Labs

选择图片预设 **Black Forest Labs (FLUX)** 时，默认使用 `https://api.bfl.ai/v1` 和 `flux-2-pro`。密钥填在单独的输入框，Oak 会通过 `x-key` 请求头提交。可以附带参考帧。Oak 按返回的轮询地址查询进度，完成后匿名下载图片。

### Luma Dream Machine

- 默认根地址：`https://api.lumalabs.ai/dream-machine/v1`
- 默认模型：`ray-2`（视频预设）
- 请求 `generations`，视频时长以秒加 `s` 传入，分辨率支持高度 540、720、1080、2160，分别对应 `540p`、`720p`、`1080p`、`4k`。
- 关键帧参考图必须是可公开访问的地址；Oak 不会自动上传本机参考帧，携带本机参考图时会提示错误。
- 通过 `generations/{{id}}` 轮询，状态字段为 `state`，成功状态为 `completed`。

## 自定义接口 JSON

选择 **自定义接口** 后在模板框中编辑 JSON。下面两个示例都可以直接修改字段后使用；示例中的 `{{...}}` 是占位符，不是实际值。

### 同步示例（一次请求直接返回图像地址）

```json
{
  "auth": "bearer",
  "path": "images/generations",
  "body": {
    "model": "{{model}}",
    "prompt": "{{prompt}}",
    "width": "{{width}}",
    "height": "{{height}}",
    "image": "{{reference}}"
  },
  "result": "data.0.url",
  "format": "url"
}
```

服务直接返回结果时不需要 `poll`。`result` 指向响应中的结果字段，上面的 `data.0.url` 表示取 `data` 数组第一项的 `url`。

### 异步示例（提交任务后轮询）

```json
{
  "auth": "bearer",
  "path": "videos",
  "body": {
    "model": "{{model}}",
    "prompt": "{{prompt}}",
    "duration": "{{seconds}}",
    "ratio": "{{ratio}}",
    "image": "{{reference}}"
  },
  "poll": {
    "id": "id",
    "path": "jobs/{{id}}",
    "status": "status",
    "success": ["done"],
    "failure": ["failed", "cancelled"],
    "interval": 2
  },
  "result": "output.url"
}
```

轮询需要 `id`（从首次响应中读取任务编号的路径）、`path`（查询路径，必须包含 `{{id}}`，或在 `poll` 内提供 `body` 以改为 POST 查询）、`status`、`success`、`failure`。`interval` 为轮询间隔秒数，范围 1–30，默认 2。成功和失败状态列表不能重叠。轮询超过 30 分钟会超时。

## 模板字段

| 字段 | 说明 |
| --- | --- |
| `path` | 必需。相对请求路径，只能包含 ASCII 字母、数字和 `- _ . /`，不能以 `//` 开头，也不能包含 `.` 或 `..` 路径段。 |
| `body` | 必需。JSON 对象，可包含下文占位符。轮询请求为 GET 时，`poll` 中省略 `body`。 |
| `auth` | 可选，默认 `bearer`。`bearer` 表示使用 `Authorization: Bearer <密钥>`；`none` 表示不发送密钥；其他合法请求头名称表示使用该请求头。 |
| `prefix` | 可选。密钥值前缀；`bearer` 默认是 `Bearer `（含末尾空格），其他情况默认为空。会按请求头规则校验。 |
| `headers` | 可选。固定的额外请求头对象；不能与鉴权头同名，也不能重复。 |
| `format` | 可选，默认 `url`。支持 `url`（结果字段为下载地址）、`base64`（结果字段为 Base64 或 `data:...;base64,...`）、`binary`（响应体本身就是媒体）。 |
| `result` | 结果字段路径，用点号分隔，数组用从 0 开始的数字下标，例如 `output.0`。`format` 为 `binary` 时可省略。 |
| `poll` | 可选。异步轮询设置，包含 `id`、`path`、`body`（可选）、`status`、`success`、`failure`、`interval`。 |

### 占位符

占位符只能作为字符串值整体出现，不能嵌入句子中，也不能出现在 JSON 键名里。

- `{{model}}`：设置中填写的模型名。
- `{{prompt}}`：本次生成的提示词。
- `{{width}}`、`{{height}}`：请求的宽和高。
- `{{seconds}}`：请求的视频时长（秒）。
- `{{ratio}}`：根据宽高计算出的 `宽:高` 比例。
- `{{reference}}`：参考图的 Data URL；没有参考图时省略该属性。
- `{{base64}}`：参考图的纯 Base64 内容；没有参考图时省略该属性。
- `{{id}}`：仅可在轮询的 `path` 和 `poll.body` 中使用，表示首次响应中读取到的任务编号。

`{{reference}}` 与 `{{base64}}` 在同一个请求体中合计只能出现一次，避免重复上传参考图。未提供参考图时，包含该占位符的属性会从请求 JSON 中省略。不要把占位符放进请求头值，请求头不支持变量。

### 请求头与安全

- 固定请求头名称只能包含字母、数字和连字符，值只能包含可打印 ASCII 字符（32–126），且不能包含 `{{`。
- `host`、`authorization`、`cookie`、`connection`、`transfer-encoding`、`upgrade`、`te`、`trailer`、`expect`、`forwarded`、`via` 以及 `Content-`、`Proxy-`、`X-Forwarded-`、`Sec-` 开头的请求头会被拒绝。
- 模板中不要填写 API 密钥；密钥在界面单独填写，并由 Oak 在请求时附加。`headers` 只放固定协议头，例如版本号或客户端名称。
- 自定义接口的根地址只能是 HTTPS 或本机 HTTP 地址，且不能包含用户名密码、查询参数或片段。

### 限制

- 模板最长 32768 个字符，JSON 最大嵌套深度 20 层；只允许上面列出的字段，字段值不能为 `null`，`body` 必须是 JSON 对象。
- 结果字段支持对象键和数组下标；如果结果本身是非空数组，会取第一项。字符串和数字可识别，缺失或空白结果会报错。
- 单次响应大小上限：`binary` 格式 256 MiB，其他格式 48 MiB。
- 轮询间隔 1–30 秒；轮询总时长上限 30 分钟；提交任务前会先校验主请求体和轮询请求体，避免配置错误导致重复付费请求。
