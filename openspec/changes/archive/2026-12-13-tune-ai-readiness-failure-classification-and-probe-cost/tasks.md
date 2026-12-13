## 1. Implementation
- [x] 1.1 失败分类器与带状态码的 Ollama 异常；业务调用按分类上报
- [x] 1.2 注册表：无法判断的失败只请求确认，不计连续失败
- [x] 1.3 拆分 `AvailableRefreshSeconds` 与 `StatusTtlSeconds`，同步配置、compose 与部署文档
- [x] 1.4 LLM 探测限制 1 个输出 token，请求侧拒绝时退回不限输出探测；Ollama 支持 `num_predict`

## 2. Verification
- [x] 2.1 分类器、Ollama 请求体与状态码、Embedding 调用上报单元测试
- [x] 2.2 注册表确认请求、复检间隔拆分、探测输出上限与退回测试
- [x] 2.3 后端全量测试与构建
