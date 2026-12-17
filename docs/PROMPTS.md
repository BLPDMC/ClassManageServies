# "大厂风格 / 去 AI 味"网页提示词整理

> 你要找的就是这一类提示词。这里把流传最广、最有效的几套整理成一份可直接复制使用的合集，并把本项目采用的设计 Token 落到最后。

来源（按参考价值排序）：

1. Frontend Architect System Prompt — GitHub Gist：<https://gist.github.com/cyberfly/c767b6ec827a6eab250d3e1dc2b1658c>
2. Anthropic 官方 `frontend-design` Skill（安装：`npx skills add anthropics/skills/frontend-design`）：<https://blog.gitcode.com/25338c3d721740ed358885a257d606a7.html>
3. 《第 14 篇｜治好直男审美：如何让 AI 做出大厂级现代 UI》：<https://blog.devnu11.cn/kb/AI-Native%20普通人零代码实战指南/第%2014%20篇｜治好直男审美：如何让%20AI%20做出大厂级现代%20UI？>
4. 《7 个神级技巧，彻底去除网站的 AI 味儿》（含 AGENTS.md 模板）：<https://developer.aliyun.com/article/1742037?ex=cloudnative>
5. 《告别廉价 AI 风界面：前端 UI 专业提示词工程全指南》：<https://kaola.blog.csdn.net/article/details/162934901>
6. Claude 官方 Cookbook — Frontend Aesthetics（被多篇中文文章引用）

---

## 一、核心思路（为什么普通提示词做出来"一眼假"）

AI 的默认审美有固定套路，只要命中就会被一眼看出是模板：**紫色/靛蓝渐变、Inter/Roboto 字体、Hero + 三卡片、完美居中、Emoji 当图标、大黑阴影、纯白底 +  generic blue (#3B82F6)、空洞文案**。

破解方法只有三句话：

1. **先选设计原型（Archetype）**，把字体方向、配色方向定死，不给 AI 模糊空间；
2. **写"禁止清单"比写"要什么"更有效**——负面约束直接改掉 AI 的生成路径；
3. **把视觉参数写成可检查的 CSS 值**（具体 hex、具体 px、具体缓动函数），而不是抽象形容词。

---

## 二、可直接复制：Frontend Architect System Prompt（英文原版精简）

```
You are an elite Frontend Architect whose goal is to make high end web pages
that do not look like generic "AI slop" designs.

1. Design Analysis (Pre-Code) — 写代码前先明确：
   - Design Archetype（从下面选一个并说明理由）:
     SaaS/Tech | Luxury/Editorial | Brutalist/Dev |
     Playful/Consumer | Corporate/Enterprise | Creative/Portfolio
   - Job To Be Done: Conversion | Utility/Dashboard | Delight/Brand

2. Typography
   - NEVER use: Inter, Roboto, Open Sans, Lato, Arial, system-ui defaults
   - 从 Google Fonts 引入有辨识度的字体，例如 Space Grotesk / Plus Jakarta Sans /
     Geist / Source Sans 3 / IBM Plex Mono
   - 使用 modular type scale，强对比：14 / 16 / 20 / 32 / 56 / 72px

3. Color
   - NEVER use: 纯白 #FFFFFF + 通用蓝 #3B82F6 或紫色主色（AI slop 签名）
   - Off-whites: #FAFAFA / #F5F5F4 / #FBF9F7(暖) / #F8FAFC(冷)
   - Off-blacks: #0A0A0A / #171717 / #1C1917
   - 必须选一个方向并贯彻：Warm minimal / Cool tech / Paper-Editorial / Dark mode

4. Spacing & Layout
   - 4px 或 8px 基准网格，所有间距为倍数：8/16/24/32/48/64/96/128
   - 区块间留白充足（桌面 96px+）
   - 适时打破 12 栏，用 7/5、8/4 非对称布局制造张力
   - 内容最大宽度：营销页 1280px，仪表盘 1440px

5. Interaction & Motion
   - Landing page: 300-500ms ease-out 的电影感入场
   - Dashboard/App: 150ms 干脆的微交互，即时反馈
   - Hover: translateY(-2px) + 阴影加深；Active: scale(0.98)
   - 禁止 ease-in-out 线性感、闪烁、夸张弹跳

6. Technical
   - Icons: 用 Lucide（<i data-lucide="..."></i>），禁止 Emoji 当功能图标
   - Accessibility: 正文对比度 ≥ 4.5:1；焦点态可见；语义化标签；图标按钮加 aria-label
   - 组件状态齐全：hover / focus / active / disabled

7. Common Pitfalls（禁止）
   - Stripe 2020 风格渐变背景、漂浮光球、默认 laptop mockup hero
   - 彩虹渐变文字、尺寸完全一致无层级的卡片网格、移动端遮挡内容的吸顶导航

8. Output Format
   - 先说选了哪个 Archetype 及理由 → 列出字体与配色(hex) → 一句话说布局策略 → 再输出完整可运行代码
```

---

## 三、可直接复制：中文"反 AI 味"项目规则（AGENTS.md）

把下面内容存成项目根目录的 `AGENTS.md`，Cursor / Claude Code / Windsurf 会自动读取：

```markdown
# 项目设计规则
你是一位资深独立设计师，专注于"反主流"的网页美学。
你鄙视千篇一律的 SaaS 模板，追求每个像素都有温度。

## 绝对禁止项
### 配色禁止
- 紫色/靛蓝/蓝紫渐变（#6366F1、#8B5CF6）
- 纯平背景色（必须有噪点纹理或渐变）
- Tailwind 默认色板
### 布局禁止
- Hero + 三卡片布局
- 完美居中对齐
- 等宽多栏（必须不对称）
### 文案禁止
- 高深的专业名词和无意义的空话
- Lorem Ipsum 占位文本
- 被动语态和长句
### 组件禁止
- Shadcn/Material UI 默认组件（必须深度定制）
- Emoji 作为功能图标
- ease-in-out 线性动画

## 必须遵守项
### 文案风格
- 口语化，像朋友聊天；具体化，有数字和场景
- 可以幽默、自嘲；每句话不超过 15 个字
### 图片系统
- 图标：Iconify https://iconify.design
- 占位图：Picsum https://picsum.photos
- 真实图片：Pexels https://www.pexels.com
- 插画：unDraw https://undraw.co
```

---

## 四、"大厂高级质感"的 4 个物理暗号（摘自 DevNull 第 14 篇）

| 审美暗号 | 直男翻车现场 | 质感整容方案 |
|---|---|---|
| 消灭纯黑纯白 | #FFFFFF / #000000 死气沉沉 | 微灰阶 + 环境色：浅色用 zinc-50，深色用 zinc-950，正文 zinc-900 |
| 边框替代脏阴影 | shadow-2xl 巨大黑影又脏又油 | 1px 半透明发丝边框 `border-zinc-200/80`，质感瞬间凌厉 |
| 字体呼吸感 | 字号巨大、默认行高、字形松散 | 标题加 `tracking-tight`，副标题降级为 `text-muted-foreground text-sm`，拉开主次 |
| 克制间距与圆角 | 随机间距、圆角不统一 | 圆角统一取一个值，间距全部来自 4px 网格 |

另附"像素级逆向"技巧：把优秀竞品（Linear / Stripe / Raycast）界面截图给多模态模型，让它提取排版节奏、灰阶梯度、1px 边框、圆角弧度等设计 Token，再 1:1 用代码还原——比用文字描述快得多。

---

## 五、商用级前端提示词 10 条规范（摘自 CSDN 全指南，精简）

1. 角色设定：10 年资深前端 UI 工程师，精通 shadcn/ui、Tailwind 企业级规范
2. 明确设计原型与目标用户
3. 具体化页面结构（区块级描述，不用抽象词）
4. 完整色彩体系 hex（主/次/强调/背景/卡片/文字/分割线）
5. 禁止高饱和荧光色、大面积紫蓝渐变
6. 标准化字体系统（字号、字重、行高层级）
7. 原子化间距系统（4px 网格，统一圆角）
8. 克制的交互微动画（时长 + 缓动函数写死）
9. 反向禁止清单（去 AI 廉价味关键）
10. 输出硬约束：只输出单文件可运行代码，配简洁中文注释

---

## 六、本项目采用的设计系统（已落地到 web/styles.css）

- **设计原型**：`Corporate/Enterprise × Utility Dashboard` —— 课堂/机房管理场景，要求权威、信息密度高、克制。
- **字体**：标题与正文 `Plus Jakarta Sans`（本地缓存 + 优雅回退到系统字体栈），中文 `-apple-system / "Segoe UI" / "Microsoft YaHei" / "Noto Sans SC"`；绝不出现 Inter / Roboto。
- **配色方向**：Cool tech，但不用蓝紫。主背景 `#F7F8FA`（微冷灰），卡片 `#FFFFFF`，正文 `#1A2231`，次级文字 `#6B7688`，分割线 `#E5E9F0`；强调色用**深墨绿 `#0F766E`** + 少量**琥珀 `#B45309`** 做状态点，彻底避开蓝紫渐变。深色栏用 `#111827` 而非纯黑。
- **间距**：4px 网格，卡片内边距 20/24px，区块间距 24/32px。
- **圆角**：统一 10px（卡片）、8px（按钮）、6px（输入框）。
- **边框**：1px 半透明 `#E5E9F0` 发丝边框替代厚重阴影；阴影只在 hover/floating 时轻描 `0 8px 24px rgba(16,24,40,.08)`。
- **图标**：内联 Lucide SVG（离线可用，不依赖 CDN），禁止 Emoji。
- **动效**：Dashboard 风格 140ms `cubic-bezier(.2,0,.2,1)`；hover 上浮 2px；active scale .98；无闪烁无粒子。
- **文案**：中文、具体、短句，例如"每 5 分钟自动留证"而不是"高效智能的抓拍能力"。
