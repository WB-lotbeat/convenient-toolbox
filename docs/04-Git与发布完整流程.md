# 04 - 从源码到发版：Git + GitHub + Release 全流程

> 适用：插件代码已经写完、VS 编译成功、在 SolidWorks 里测试正常。  
> 本文只讲「怎么把代码传上去、怎么打包给别人、以后怎么更新」，不涉及任何插件功能代码。
>
> 环境：Windows 11 + 「在终端中打开」的 Windows 终端（默认是 PowerShell）+ SolidWorks 2018/2024。  
> 时间：2026-12-02

---

## 目录

- [0. 先搞清楚三件事（不然一定会乱）](#0-先搞清楚三件事不然一定会乱)
- [1. 装 Git 并打开正确的终端](#1-装-git-并打开正确的终端)
- [2. 本地 Git 配置（只做一次）](#2-本地-git-配置只做一次)
- [3. .gitignore：告诉 Git 什么不要传](#3-gitignore告诉-git-什么不要传)
- [4. 首次上传代码到 GitHub](#4-首次上传代码到-github)
- [5. 打包 Release 安装包](#5-打包-release-安装包)
- [6. 在 GitHub 上发布 Release](#6-在-github-上发布-release)
- [7. 版本号规范](#7-版本号规范)
- [8. 后续迭代更新（改代码 → 发新版）](#8-后续迭代更新改代码--发新版)
- [9. 小白避坑清单](#9-小白避坑清单)
- [10. 一页纸检查清单](#10-一页纸检查清单)
- [附录 A：.gitignore 全文](#附录-agitignore-全文)
- [附录 B：注册/卸载 bat 说明与全文](#附录-b注册卸载-bat-说明与全文)
- [附录 C：README.md](#附录-creadmemd)

---

## 0. 先搞清楚三件事（不然一定会乱）

### 0.1 三个名词

| 名词                 | 大白话                          | 在你的项目里是什么                  |
| ------------------ | ---------------------------- | -------------------------- |
| **源码**             | 你写的 `.cs` 文件、`.sln` 工程、图标、文档 | GitHub 仓库里那一堆文件            |
| **仓库（Repository）** | GitHub 上的一个「项目文件夹」，带历史记录     | `convenient-toolbox`       |
| **Release（发行版）**   | 仓库旁边单独挂的「下载专区」，放打包好的安装包      | `convenient-toolbox-v1.0.0.zip` |

### 0.2 源码 和 安装包 是两回事（最容易混的一步）

|         | 源码                           | Release 安装包                                         |
| ------- | ---------------------------- | --------------------------------------------------- |
| 放在哪     | 仓库的文件列表里                     | 仓库右侧 **Releases** 页面里                               |
| 什么东西    | `.cs` `.csproj` `.sln` `.md` | `ConvenientToolbox.dll` + 4 个 Interop DLL + 2 个 bat |
| 谁能用     | 只有会装 VS 的开发者                 | 任何装了 SolidWorks 的同事，解压双击就能装                         |
| 怎么产生    | 你写代码                         | **VS 编译 → 手动复制文件 → 压缩成 zip → 上传**                   |
| 会不会自动同步 | 会（`git push` 就上去了）           | **不会**，必须每次手动新建 Release                             |

> 一句话记住：**`git push` 只传源码，永远不传安装包。安装包要单独上传到 Release。**

### 0.3 Git 的四个区域

```
① 工作区            ② 暂存区            ③ 本地仓库          ④ GitHub 远程仓库
你正在编辑的文件  →  准备提交的文件  →  .git 里的历史  →  网上的仓库
                git add .        git commit        git push
                ←────────────────────────────────
                        git pull / git clone
```

| 区域     | 在哪                                     | 你可以怎么理解             |
| ------ | -------------------------------------- | ------------------- |
| ① 工作区  | `D:\SWAddin\ConvenientToolbox\` 里的文件本身 | 你随手改，改了但没提交 = 只在①   |
| ② 暂存区  | `.git\index`（看不见）                      | 「这次提交我要带上这几个文件」的购物车 |
| ③ 本地仓库 | `.git\` 文件夹                            | 本机的存档点，断网也有历史       |
| ④ 远程仓库 | github.com 上                           | 备份 + 分享，`push` 才会上传 |

### 0.4 术语小词典

| 术语                   | 解释                                                    |
| -------------------- | ----------------------------------------------------- |
| **Git**              | 装在你电脑上的版本管理软件，负责记录「谁在什么时候改了哪一行」                       |
| **GitHub**           | 一个网站，用来存放 Git 仓库，顺便提供 Release 下载区                     |
| **终端 / PowerShell**  | 一个用打字下命令的窗口。Win11 的「在终端中打开」打开的就是它                     |
| **`cd`**             | change directory，切换当前文件夹                              |
| **仓库初始化 `git init`** | 在项目文件夹里建一个 `.git` 隐藏文件夹，从此这个文件夹被 Git 管理               |
| **提交 `commit`**      | 给当前所有改动拍一张快照，附一句说明                                    |
| **推送 `push`**        | 把本地仓库的快照上传到 GitHub                                    |
| **拉取 `pull`**        | 把 GitHub 上的新内容下载回本地                                   |
| **分支 `branch`**      | 一条独立的开发线。个人项目只用 `main` 一条就够                           |
| **`origin`**         | 给「GitHub 上那个仓库的网址」起的别名，打字短一点                          |
| **标签 `tag`**         | 给某次提交贴一个名字，比如 `v1.0.0`，用来标记「这是 1.0.0 版」               |
| **`.gitignore`**     | 一个文本文件，列出「不要被 Git 管」的文件/文件夹                           |
| **PAT（个人访问令牌）**      | GitHub 的「密码替代品」，一串以 `ghp_` 开头的字符。2021 年后 push 不能用账号密码 |
| **GCM**              | Git Credential Manager，装 Git 时自带的登录助手，会弹浏览器让你授权       |

---

## 1. 装 Git 并打开正确的终端

### 1.1 这一步干嘛

Git 不是 Windows 自带的。没装 Git，终端里敲 `git` 会提示「不是内部或外部命令」。

> 你说「右键没有 Git Bash Here」—— 有两种可能：
>
> 1. 根本没装 Git；
> 2. 装了，但 Win11 把右键菜单折叠了（要点「显示更多选项」才看得到旧菜单）。
>
> 不管哪种，**我们按你的要求用「在终端中打开」**，效果一样，还不用切换窗口。

### 1.2 操作：先检查有没有装

1. 打开文件资源管理器，进入 `D:\SWAddin\ConvenientToolbox`；
2. 在**文件夹空白处**按住 `Shift` + 鼠标右键 → 选 **「在此处打开 PowerShell 窗口」**；  
   （如果只看到「在终端中打开」，点它也一样）
3. 在窗口里输入：

```powershell
git --version
```

**成功的标志**（版本号不用一样，有 `git version` 就行）：

```
git version 2.47.1.windows.1
```

**如果显示**：

```
git : 无法将“git”项识别为 cmdlet、函数、脚本文件或可运行程序的名称。
```

→ 说明没装（或装了但没加进 PATH），继续 1.3。

### 1.3 操作：安装 Git

1. 浏览器打开 <https://git-scm.com/download/win>；
2. 点 **「Click here to download」**（64-bit Git for Windows Setup），下载一个 `.exe`；
3. 双击安装，一路 **Next**，**只有这一页要注意**：
   > 到 **「Adjusting your PATH environment」** 这一页时，  
   > 选中间那个 **「Git from the command line and also from 3rd-party software」**（默认就是它）。  
   > 选了第一个（Only from Git Bash）的话，终端里就用不了 git。
4. 其余全部默认，最后点 **Install** → **Finish**。

**关键：装完必须关掉所有终端窗口，重新开一个。** 新开的终端才会读到新的 PATH。

重新打开终端，再敲一次：

```powershell
git --version
```

看到 `git version 2.x.x.windows.1` 就通过了。

### 1.4 关于「在终端中打开」的两个注意点

| 注意点                                       | 说明                                                                              |
| ----------------------------------------- | ------------------------------------------------------------------------------- |
| 提示符长这样 `PS D:\SWAddin\ConvenientToolbox>` | 前面有 `PS` = 你在 PowerShell 里。**PowerShell 和 cmd 的命令不完全一样**，本文所有命令都是给 PowerShell 的 |
| 切盘符不用 `/d`                                | cmd 里要 `cd /d D:\xxx`，PowerShell 直接 `cd D:\xxx` 就行                              |

**打不开终端时的替代办法**：在资源管理器的**地址栏**（显示 `D:\SWAddin\ConvenientToolbox` 的那一栏）点一下，输入 `powershell`，回车。

---

## 2. 本地 Git 配置（只做一次）

### 2.1 这一步干嘛

Git 每做一次提交，都会把「作者名字 + 邮箱」写进历史记录。**不配置就不让你提交**，  
会报 `Please tell me who you are`。

这个配置存在你电脑的用户目录里，**整台机器只配一次**，以后所有项目通用。

### 2.2 操作：4 条命令

在终端里**逐条**复制执行（一条回车一次，等它执行完再敲下一条）。

**第 1 条：告诉 Git 你叫什么**（会显示在 GitHub 的提交记录里）

```powershell
git config --global user.name "ZhangSan"
```

> 双引号里的内容换成你的名字或昵称。**建议用英文或拼音**，中文在某些终端里会乱码。  
> 这个名字不需要和 GitHub 账号一致，但一致更好认。

**第 2 条：告诉 Git 你的邮箱**

```powershell
git config --global user.email "zhangsan@example.com"
```

> 换成你注册 GitHub 用的邮箱（或任意常用邮箱）。GitHub 靠这个邮箱把提交和你的账号关联起来。

**第 3 条：让新建仓库默认分支叫 `main`**

```powershell
git config --global init.defaultBranch main
```

> 老版本 Git 默认叫 `master`，GitHub 现在默认叫 `main`。名字不一致会在推送时多一步，  
> 提前统一成 `main` 省事。

**第 4 条：让中文文件名正常显示 + 统一换行符**

```powershell
git config --global core.quotepath false
git config --global core.autocrlf true
```

> `core.quotepath false`：不设的话，中文文件名在 `git status` 里会显示成 `\346\226\207\344\273\266` 这种乱码。  
> `core.autocrlf true`：Windows 用 CRLF 换行、Linux 用 LF，这条让 Git 自动转换，避免「每一行都提示改动」。

### 2.3 验证

```powershell
git config --global --list
```

**成功的标志**（能看到你刚填的 4 项）：

```
user.name=ZhangSan
user.email=zhangsan@example.com
init.defaultbranch=main
core.quotepath=false
core.autocrlf=true
```

### 2.4 报错怎么办

| 报错                                       | 原因                           | 解决                                              |
| ---------------------------------------- | ---------------------------- | ----------------------------------------------- |
| `git : 无法将"git"项识别为...`                  | Git 没装 / 装了没进 PATH / 装完没重开终端 | 重开终端；还不行重装 Git 并选「Git from the command line...」 |
| 命令敲完什么都没有，直接回到提示符                        | 正常。`git config` 成功时不输出任何东西   | 用 `--list` 验证                                   |
| `warning: user.name has multiple values` | 配了多次                         | 不影响，最后一次生效                                      |

---

## 3. .gitignore：告诉 Git 什么不要传

### 3.1 这一步干嘛

编译一次，`bin\` 和 `obj\` 里会多出几十个文件、几十 MB。这些文件：

- **不是源码**，是从源码生成的；
- 每次编译都会变，传上去毫无意义；
- 会让仓库体积暴涨，`git status` 里刷屏几百行。

`.gitignore` 就是一张「黑名单」，列在里面的文件 Git 一律当没看见。

> ⚠️ **必须在第一次 `git add` 之前就放好**。已经提交过的文件，后来加进 `.gitignore` 也不会自动消失（第 9 节有补救办法）。

### 3.2 我已经把文件放好了

完整内容在 **`D:\SWAddin\ConvenientToolbox\.gitignore`**，全文见[附录 A](#附录-agitignore-全文)。  
它挡掉了 6 类东西：

| 类别      | 例子                            | 为什么挡              |
| ------- | ----------------------------- | ----------------- |
| VS 临时文件 | `.vs\`、`*.user`               | 只是你本机的窗口布局        |
| 编译产物    | `bin\`、`obj\`、`*.dll`、`*.pdb` | 每次编译都变，体积大        |
| 打包目录    | `发布\`、`*.zip`                 | 安装包走 Release，不进仓库 |
| 运行诊断    | `ConvenientToolbox-*.txt`     | 插件运行时生成的临时文本      |
| 系统杂项    | `Thumbs.db`、`desktop.ini`     | Windows 自动生成      |
| 本地配置    | `whitelist.txt`               | 各人机器上的设置          |

### 3.3 如果你想自己新建（避免建成 `.gitignore.txt`）

Windows 资源管理器默认**隐藏已知扩展名**，所以你输入 `.gitignore`，实际可能变成 `.gitignore.txt` ——  
文件名多了一个 `.txt`，Git 完全不认识它，等于没写。

三种可靠做法，任选一种：

**方法 A（最稳）：用 PowerShell 建**

```powershell
cd D:\SWAddin\ConvenientToolbox
New-Item -ItemType File -Name ".gitignore" -Force
```

**方法 B：用记事本「另存为」**

1. 打开记事本，粘贴内容；
2. 文件 → 另存为；
3. 「保存类型」选 **所有文件 (\*.\*)**；
4. 「文件名」输入 **`".gitignore"`**（**连英文双引号一起输入**，双引号能强制保留开头的点、并禁止加 `.txt`）；
5. 保存位置选 `D:\SWAddin\ConvenientToolbox`；
6. 「编码」选 **UTF-8**。

**方法 C：在 Visual Studio 里建**

右键项目 → 添加 → 新建项 → 选「文本文件」→ 文件名填 `.gitignore` → 添加。

### 3.4 验证文件名对不对

在终端里执行：

```powershell
Get-ChildItem -Force -Filter ".gitignore*"
```

**正确的样子**（只有一行，名字就是 `.gitignore`）：

```
    Directory: D:\SWAddin\ConvenientToolbox

Mode                 LastWriteTime         Length Name
----                 -------------         ------ ----
-a---          2026/12/2    11:20           1834 .gitignore
```

**错误的样子**（多了 `.txt`）：

```
-a---          2026/12/2    11:20           1834 .gitignore.txt
```

改回来：

```powershell
Rename-Item ".gitignore.txt" ".gitignore"
```

> 顺带建议：在资源管理器「查看」里勾上 **「文件扩展名」**。  
> 从今往后任何文件都不会再被 Windows 偷偷加后缀，能省掉一大半莫名其妙的坑。

---

## 4. 首次上传代码到 GitHub

### 4.1 这一步干嘛

把本地这个文件夹变成一个 Git 仓库（`git init`），提交一次（`git commit`），  
再和 GitHub 上的空仓库连起来（`git remote`），最后推上去（`git push`）。

### 4.2 操作：进入项目目录

先确认终端在项目根目录。**根目录 = 有 `.sln` 文件的那一层**，不是 `bin` 也不是 `Tabs`。

```powershell
cd D:\SWAddin\ConvenientToolbox
```

验证一下位置对不对：

```powershell
Get-ChildItem
```

**成功的标志**：能看到 `ConvenientToolbox.sln`、`Tabs`、`Addin`、`.gitignore` 等。

> 如果提示 `cd : 找不到路径`，说明路径打错了。可以在资源管理器里进入该文件夹，  
> 地址栏复制完整路径，粘贴到 `cd` 后面（粘贴时用右键，PowerShell 里 Ctrl+V 有时不灵）。

### 4.3 第 1 条命令：初始化仓库

```powershell
git init
```

**成功的标志**：

```
Initialized empty Git repository in D:/SWAddin/ConvenientToolbox/.git/
```

它做的事：在当前文件夹里建一个隐藏的 `.git` 文件夹，**以后所有历史都存在这里**。  
删掉 `.git` = 这个文件夹不再受 Git 管理（但文件本身还在）。

### 4.4 第 2 条命令：看看 Git 眼里有哪些文件

```powershell
git status
```

**成功的标志**（第一次会看到一大片红色，正常）：

```
On branch main

No commits yet

Untracked files:
  (use "git add <file>..." to include in what will be committed)
        .gitignore
        Addin/
        ConvenientToolbox.csproj
        ConvenientToolbox.sln
        ...
```

**关键检查**：这个列表里**不应该出现** `bin/`、`obj/`、`.vs/`。  
如果出现了，说明 `.gitignore` 没生效（可能被命名成了 `.gitignore.txt`，回第 3.4 节）。

### 4.5 第 3 条命令：全部加入暂存区

```powershell
git add .
```

> `.` 表示「当前文件夹下所有文件」。注意 `add` 和 `.` 之间有空格。

**成功的标志**：**什么都不输出**，直接回到提示符。这是正常的。

再确认一次：

```powershell
git status
```

现在应该变成绿色的一片：

```
Changes to be committed:
  (use "git restore --staged <file>..." to unstage)
        new file:   .gitignore
        new file:   Addin/SwAddin.cs
        ...
```

> 顺便看一眼最后一行 `XX files changed`，心里有个数。  
> 如果这里是几百个文件、包含 `.dll`，停下来，回第 3 节检查 `.gitignore`。

### 4.6 第 4 条命令：提交（拍快照）

```powershell
git commit -m "feat: 首个版本 v1.0.0，完成配置整理功能"
```

> `-m` 后面是「这次提交干了什么」，用一句话说清。中文可以，建议加前缀（见 8.3）。

**成功的标志**：

```
[main (root-commit) 3f2a1b7] feat: 首个版本 v1.0.0，完成配置整理功能
 42 files changed, 8621 insertions(+)
 create mode 100644 .gitignore
 create mode 100644 Addin/SwAddin.cs
 ...
```

`3f2a1b7` 是这次提交的编号（哈希），每次都不一样。

> **如果报** `Author identity unknown` / `Please tell me who you are`：  
> 第 2 节的 `user.name` 和 `user.email` 没配好，回去配。

### 4.7 第 5 步：在 GitHub 上建一个空仓库

这一步在**浏览器**里做。

1. 打开 <https://github.com> 并登录；
2. 右上角 **「+」** → **「New repository」**；
3. 逐项填写：

| 选项                    | 填什么                            | 为什么                                                           |
| --------------------- | ------------------------------ | ------------------------------------------------------------- |
| **Owner**             | 你的账号                           | 默认                                                            |
| **Repository name**   | `convenient-toolbox`           | 建议英文小写加横线；用中文会让网址变成 `%E5%B7%A5...` 这种乱码                       |
| **Description**       | `SolidWorks 装配体按零件类型自动生成配置的插件` | 可选，仓库简介                                                       |
| **Public / Private**  | **选 Public**                   | ⚠️ Private 仓库的 Release 只有你自己能下载，**别人点开是 404**。要给别人下载必须 Public |
| **Add a README file** | **不要勾**                        | 本地已经有 README 了，勾了会产生两个不相干的历史，推送时报 `rejected`                  |
| **Add .gitignore**    | **选 None**                     | 同上，本地已经有                                                      |
| **Choose a license**  | None                           | 内部工具，先不选                                                      |


1. 点绿色按钮 **「Create repository」**；
2. 跳转后的页面会显示一堆命令 —— **别照着敲**，看第 4.8 节，我给你对好号的版本。

**成功的标志**：页面标题是你的仓库名，中间写着  
`Quick setup — if you've done this kind of thing before`，仓库是**空的**。

### 4.8 第 6 条命令：把本地仓库和 GitHub 连起来

回到终端（**还在 `D:\SWAddin\ConvenientToolbox`**），执行：

```powershell
git remote add origin https://github.com/你的GitHub用户名/convenient-toolbox.git
```

> 把 `你的GitHub用户名` 换成真的用户名。整条命令可以从 GitHub 页面上那一块复制，  
> 它是 `git remote add origin https://github.com/xxx/convenient-toolbox.git` 这一行。
>
> `origin` 只是给这个网址起的别名，意思是「源头」。

**成功的标志**：无输出。验证：

```powershell
git remote -v
```

```
origin  https://github.com/xxx/convenient-toolbox.git (fetch)
origin  https://github.com/xxx/convenient-toolbox.git (push)
```

### 4.9 第 7 条命令：推送

```powershell
git push -u origin main
```

- `push`：上传
- `-u`：记住「以后 `git push` 默认就推这里」，只需写这一次
- `origin main`：推到 origin 的 main 分支

**这时可能弹窗**：

- 弹出一个 **Git Credential Manager** 窗口，让你选 `Browser` / `Device` → 选 **Browser**，  
  浏览器会打开 GitHub 授权页 → 点 **Authorize** → 回终端自动继续。**这一步只需做一次。**
- 如果终端里直接让你输入 `Username` / `Password`：
  - Username 填 GitHub 用户名；
  - **Password 不能填账号密码**（GitHub 2021 年起禁用），要填 **PAT**（见 4.10）。

**成功的标志**：

```
Enumerating objects: 48, done.
Counting objects: 100% (48/48), done.
Delta compression using up to 12 threads
Compressing objects: 100% (41/41), done.
Writing objects: 100% (48/48), 128.44 KiB | 2.10 MiB/s, done.
Total 48 (delta 3), reused 0 (delta 0), pack-reused 0
To https://github.com/xxx/convenient-toolbox.git
 * [new branch]      main -> main
branch 'main' set up to track 'origin/main'.
```

刷新 GitHub 页面：文件和文件夹都出现了 → **首次上传完成**。

### 4.10 备用：创建 PAT（仅当提示密码错误时）

1. GitHub 右上角头像 → **Settings**；
2. 左侧拉到最底 → **Developer settings**；
3. **Personal access tokens** → **Tokens (classic)**；
4. 右上 **Generate new token** → **Generate new token (classic)**；
5. Note 填 `SWAddin-push`；Expiration 选 `90 days` 或 `No expiration`；
6. 勾选 **`repo`** 这一个就够了（它包含下面所有子项）；
7. 拉到底 → **Generate token**；
8. 页面显示 `ghp_xxxxxxxxxxxx`，**立刻复制**——离开页面就再也看不到了；
9. 回到终端，`Password` 那里粘贴这串 `ghp_...`（粘贴不显示字符，是正常的，直接回车）。

> PAT 相当于一串长期有效的密码。别截图、别发群里。泄露了就到同一页面 **Revoke** 掉重发一个。

### 4.11 首次上传常见报错

| 报错                                                   | 原因                          | 解决                                                              |
| ---------------------------------------------------- | --------------------------- | --------------------------------------------------------------- |
| `remote origin already exists`                       | 之前加过 origin                 | `git remote set-url origin https://github.com/xxx/仓库名.git` 覆盖   |
| `src refspec main does not match any`                | 还没 `commit`，或分支名不是 main     | 先 `git commit`；再 `git branch -M main`                           |
| `! [rejected] main -> main (fetch first)`            | GitHub 仓库不是空的（建库时勾了 README） | `git pull origin main --allow-unrelated-histories` 再 `git push` |
| `Support for password authentication was removed`    | 用了账号密码                      | 改用 PAT（4.10）                                                    |
| `fatal: unable to access ... Could not resolve host` | 网络/DNS 问题                   | 换网络（手机热点）重试；公司网络可能要配代理                                          |
| `OpenSSL SSL_read: Connection was reset`             | 网络被中断                       | 重试；仍失败见第 9 节                                                    |
| `schannel: ... CRYPT_E_NO_REVOCATION_CHECK (0x80092012)` | 查证书吊销列表连不上（公司网/代理常见） | 见 9.4.1，两条命令二选一 |
| `warning: LF will be replaced by CRLF`               | 换行符自动转换提示                   | **不用管**，不是错误                                                    |

---

## 5. 打包 Release 安装包

### 5.1 这一步干嘛

把「编好的 DLL + 依赖 DLL + 两个 bat + 安装说明」收进一个文件夹，压缩成 zip。  
这个 zip 才是给同事下载的东西。

**为什么不能直接把 `bin\x64\Debug` 压了发出去**：里面还有 `.pdb`（调试符号）、`.tlb` 等，  
而且 Debug 版带调试信息、体积更大。发版用 **Release 配置**编译出来的。

### 5.2 第 1 步：用 Release 配置重新编译

1. **完全退出 SolidWorks**（DLL 被占用会编译失败）；
2. **以管理员身份**打开 Visual Studio（右键 VS 图标 → 以管理员身份运行）；
3. 打开 `ConvenientToolbox.sln`；
4. 顶部工具栏两个下拉框：左边选 **Release**，右边选 **x64**；
5. 菜单 **生成 → 重新生成解决方案**；
6. 看「输出」窗口最后一行。

**成功的标志**：

```
========== 重新生成: 成功 1 个，失败 0 个，跳过 0 个 ==========
```

产物在 `D:\SWAddin\ConvenientToolbox\bin\x64\Release\`。

> 编译时如果你看到 `regasm ... 已退出，代码为 1`（MSB3073），是 VS 没有管理员权限，  
> 关掉 VS 用管理员重开再编译。

### 5.3 第 2 步：建打包目录

在终端里执行（**版本号按实际情况改**，这次是 1.0.0）：

```powershell
New-Item -ItemType Directory -Path "D:\SWAddin\发布\convenient工具箱-v1.0.0" -Force
```

> `发布` 这个目录**放在仓库外面**（`D:\SWAddin\发布`，不是 `D:\SWAddin\ConvenientToolbox\发布`），  
> 这样它永远不会被误提交。`.gitignore` 里也挡了一层。

### 5.4 第 3 步：复制文件

一条一条执行：

```powershell
# 1) 主程序 DLL
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\ConvenientToolbox.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.0\"

# 2) SolidWorks 接口 DLL（4 个，用通配符一次复制）
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\SolidWorks.Interop.*.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.0\"
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\solidworkstools.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.0\"

# 3) 注册/卸载脚本 + 安装说明
Copy-Item "D:\SWAddin\ConvenientToolbox\release\*" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.0\" -Force
```

> `#` 开头的行是注释，可以一起粘贴，PowerShell 会忽略。  
> 如果提示 `找不到路径`，先确认 5.2 的 Release 编译确实成功了（`bin\x64\Release\` 里要有 DLL）。

### 5.5 第 4 步：检查内容

```powershell
Get-ChildItem "D:\SWAddin\发布\convenient工具箱-v1.0.0"
```

**必须有这 8 个文件**：

```
ConvenientToolbox.dll              ← 你的插件
SolidWorks.Interop.sldworks.dll    ← 依赖
SolidWorks.Interop.swconst.dll     ← 依赖
SolidWorks.Interop.swpublished.dll ← 依赖
solidworkstools.dll                ← 依赖（图标加载用）
注册插件.bat
卸载插件.bat
安装说明.txt
```

少任何一个，别人装上都跑不起来。特别是那 4 个 Interop DLL —— 新手最常漏的就是它们。

### 5.6 第 5 步：压缩成 zip

```powershell
Compress-Archive -Path "D:\SWAddin\发布\convenient工具箱-v1.0.0\*" -DestinationPath "D:\SWAddin\发布\convenient-toolbox-v1.0.0.zip" -Force
```

> `-Path` 结尾的 `\*` 表示「压文件夹里的内容」，不是「压文件夹本身」。  
> 加 `\*` 后，别人解压出来直接是文件，不会多套一层目录。  
> `-Force` 表示已存在同名 zip 就覆盖。

**成功的标志**：`D:\SWAddin\发布\` 下出现 `convenient-toolbox-v1.0.0.zip`，大约几 MB。

> **懒人办法**：也可以在资源管理器里选中那 8 个文件 → 右键 → 「压缩为 ZIP 文件」。  
> 区别是 Win11 会把 zip 命名为「注册插件.zip」之类，记得改名成 `convenient-toolbox-v1.0.0.zip`。

### 5.7 发出去之前自己先测一遍（强烈建议）

1. 新建一个空文件夹，比如 `D:\测试安装\`；
2. 把 zip **解压**进去；
3. 关掉 SolidWorks；
4. 右键 `注册插件.bat` → 以管理员身份运行 → 看到 `[成功]`；
5. 启动 SolidWorks → 工具 → 插件 → 能看到「convenient工具箱」→ 打勾 → 顶部出现选项卡；
6. 关掉 SW，右键 `卸载插件.bat` → 运行 → 再开 SW，插件消失。

这 6 步过了，说明这个包是完整的。**测试完记得重新注册回你自己的目录**，  
否则 SW 里再也找不到插件。

---

## 6. 在 GitHub 上发布 Release

### 6.1 这一步干嘛

在仓库里建一个「版本节点」，把 zip 挂上去，别人才能下载。

**为什么还要打 tag**：Release 必须挂在一个 tag 上。tag 就像给某次提交贴的便签——  
以后你能一眼看出「1.0.0 版对应的是哪一天的哪一次代码」。

### 6.2 操作（全在网页上点）

**第 1 步** 打开仓库主页，点右侧的 **「Releases」**（如果没有，点右边的 **「Create a new release」**）。

**第 2 步** 点 **「Draft a new release」**。

**第 3 步** 填表：

| 字段                            | 填什么                                  | 说明                                                  |
| ----------------------------- | ------------------------------------ | --------------------------------------------------- |
| **Choose a tag**              | 输入 `v1.0.0`                          | 输入后下面会出现 **「Create new tag: v1.0.0 on publish」**，点它。**不点这一项，Tag 就是空的，Publish 按钮点不动** |
| **Target**                    | `main`                               | 这个 tag 指向哪个分支的最新提交                                  |
| **Release title**             | `v1.0.0 首个可用版本`                      | 显示在 Releases 列表里的大标题                                |
| **Describe this release**     | 见下面模板                                | 写清楚这版有什么、怎么装                                        |
| **Set as the latest release** | 保持勾选                                 | 让它是「最新版」                                            |
| **Set as a pre-release**      | 不勾                                   | 只有测试版才勾                                             |
| **Attach binaries**           | 把 `convenient-toolbox-v1.0.0.zip` **拖进去** | 这是最关键的一步                                            |

> **安装包文件名一律用英文**（`convenient-toolbox-v1.0.0.zip`）。实测：上传 `convenient-toolbox-v1.0.0.zip`
> 时 GitHub 会把两个中文字替换成两个点，页面显示成 `convenient..-v1.0.0.zip`，下载下来文件名是残的。
> 本地文件夹名可以是中文，**只有上传的那个 zip 必须英文名**。

**Release 说明模板**（直接复制改）：

```markdown
## 本次更新

- 首个公开版本
- 支持「一键检查零件类型」：扫描当前装配体及全部子装配
- 支持批量修改并写入自定义属性「零件类型」
- 支持「一键生成配置」：按零件类型自动生成同名配置并压缩无关零件

## 安装方法

1. 下载下方 `convenient-toolbox-v1.0.0.zip`
2. 解压到固定目录（如 `D:\SWAddin\convenient工具箱\`），之后不要再移动
3. 关闭 SolidWorks
4. 右键 `注册插件.bat` → 以管理员身份运行
5. 启动 SolidWorks → 工具 → 插件 → 勾选 convenient工具箱

## 系统要求

- Windows 10/11 64 位
- SolidWorks 2018 及以上
- .NET Framework 4.8
```

**第 4 步** 点 **「Publish release」**（不是 Save draft）。

> **发出去之后会自动发生什么**：从 1.1.0 起插件带自动更新功能。
> Release 一旦 Publish，装着旧版的电脑下次启动 SolidWorks 约 8 秒后就会收到「发现新版本」提示
> —— 前提是 tag 比他们本地版本大、**没勾 Pre-release**、附件里有 zip。
> 机制与排错见 `05-插件自动更新.md`。

**成功的标志**：页面跳到 Release 详情页，标题是 `v1.0.0 首个可用版本`，  
下面 **Assets** 区域有两条：

```
Source code (zip)          ← GitHub 自动生成，是源码
Source code (tar.gz)
convenient-toolbox-v1.0.0.zip ← 你上传的安装包
```

> 那两条 `Source code` 是 GitHub 每次自动附带的源码压缩包。  
> 别人下载它们**装不了插件**，README 里已经提醒过要去 Assets 找 zip。

### 6.3 验证

1. 打开一个**没登录 GitHub 的浏览器**（或隐身窗口）；
2. 访问 `https://github.com/你的用户名/convenient-toolbox/releases`；
3. 能看到 v1.0.0，能点下载。

能下载 = 发布成功。

> 如果别人打开是 404：仓库是 **Private** 的。改成 Public（Settings → 最下面 Danger Zone → Change visibility）。

---

## 7. 版本号规范

### 7.1 格式

```
v主版本号 . 次版本号 . 修订号
  v1     . 0       . 0
```

| 什么时候 +1                    | 例子                | 说明                       |
| -------------------------- | ----------------- | ------------------------ |
| **修订号 +1**（1.0.0 → 1.0.1）  | 修了个 bug、改了提示文字    | 功能没变，用法没变，**用户直接覆盖升级就行** |
| **次版本号 +1**（1.0.1 → 1.1.0） | 加了个新功能（比如多一个 Tab） | 旧用法照样能用，**向后兼容**         |
| **主版本号 +1**（1.1.0 → 2.0.0） | 配置生成规则大改、属性名变了    | 旧数据/旧用法要跟着改，**不兼容**      |

**修订号归零规则**：升了次版本号，修订号清零（1.3.5 → 1.4.0，不是 1.4.5）。

### 7.2 四处要同步改

版本号不是只有 tag 一个地方。改版本时**这四个地方必须一致**：

| # | 位置                           | 改什么                                                                                     |
| - | ---------------------------- | --------------------------------------------------------------------------------------- |
| 1 | `Core\AppVersion.cs`         | `public const string Value = "1.0.0";` ← **自动更新拿它和线上比大小，漏改会导致更新失效**               |
| 2 | `Properties\AssemblyInfo.cs` | `[assembly: AssemblyVersion("1.0.0.0")]` 和 `[assembly: AssemblyFileVersion("1.0.0.0")]` |
| 3 | zip 文件名                      | `convenient-toolbox-v1.0.0.zip`（**全英文**，中文名会被 GitHub 替换成点）                              |
| 4 | GitHub Release 的 tag         | `v1.0.0`                                                                                |

> `AssemblyVersion` 是 4 段（`1.0.0.0`），tag 是 3 段（`v1.0.0`），多出来的第 4 段固定写 `0` 就行。  
> **1 和 2 不一致**时插件不报错，但会在 `%AppData%\ConvenientToolbox\update-log.txt` 写一条
> `【版本不一致】`，而且自动更新会判断错，所以别只改一处。详见 `05-插件自动更新.md`。

### 7.3 预发布版本（可选）

还在测、没打算给别人用的版本，可以用 `v1.1.0-beta.1`，发布时勾 **「Set as a pre-release」**。  
它会显示成 Pre-release，不会被当成「最新版」推荐给下载者。

---

## 8. 后续迭代更新（改代码 → 发新版）

### 8.1 完整循环图

```
① 改代码  →  ② VS 编译  →  ③ SolidWorks 实测  →  ④ 改版本号
                                                        ↓
⑧ 发新 Release  ←  ⑦ 压 zip  ←  ⑥ 打包目录  ←  ⑤ git 提交 + 推送
```

**关键：②③ 没通过就不要 ⑤。** 推上去的代码至少要是能编译、能跑的。  
GitHub 不检查你的代码对不对，但半年后你想回退到某个版本时，会感谢现在的自己。

### 8.2 第 ① 步：改代码

正常改，改完保存。这一步和 Git 无关。

### 8.3 第 ②③ 步：编译 + 实测

1. 完全退出 SolidWorks；
2. VS（管理员）→ 配置选 **Release** / **x64** → 生成解决方案；
3. 打开 SolidWorks，打开测试装配体，把这次改的功能点过一遍；
4. 没问题再往下。

> 日常小改动可以先用 **Debug** 编译调试，发版前再切 Release 编一次。  
> 注意：切配置会改变「注册表里指向哪个 DLL」。Debug/Release 都注册的是各自目录下的 DLL，  
> 你最后一次编译哪个，SW 就加载哪个。

### 8.4 第 ④ 步：改版本号

打开 `Properties\AssemblyInfo.cs`，改这两行（假设这次修了个 bug，从 1.0.0 → 1.0.1）：

```csharp
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]
```

保存后**重新编译一次**（版本号是编译进 DLL 的，不重编不生效）。

### 8.5 第 ⑤ 步：提交并推送

先看改了什么：

```powershell
cd D:\SWAddin\ConvenientToolbox
git status
```

```
On branch main
Your branch is up to date with 'origin/main'.

Changes not staged for commit:
        modified:   Properties/AssemblyInfo.cs
        modified:   Tabs/ConfigOrganizer/ConfigGenerator.cs

Untracked files:
        Tabs/ConfigOrganizer/NewHelper.cs
```

**逐行看懂它**：

- `modified:` = 改过的已有文件；
- `Untracked files:` = 新加的、Git 还不认识的文件；
- **如果这里出现了 `bin/`、`obj/`、`*.dll`** → `.gitignore` 没生效，停下来回第 3 节。

想细看某个文件改了什么（可选，但很有用）：

```powershell
git diff Tabs/ConfigOrganizer/ConfigGenerator.cs
```

> 按 `q` 退出查看。绿色 `+` 是新增行，红色 `-` 是删除行。

提交三步：

```powershell
git add .
git commit -m "fix: 修复一键生成配置后子装配窗口未关闭的问题"
git push
```

> 第 6 节之后 `git push` 就不用再带 `origin main` 了（`-u` 已经记住），敲 `git push` 即可。

**成功的标志**：

```
[main 7c1d9e2] fix: 修复一键生成配置后子装配窗口未关闭的问题
 2 files changed, 46 insertions(+), 12 deletions(-)
...
To https://github.com/xxx/convenient-toolbox.git
   3f2a1b7..7c1d9e2  main -> main
```

### 8.6 提交信息怎么写（不用太讲究，但别写「改了一下」）

| 前缀          | 用于          | 例子                         |
| ----------- | ----------- | -------------------------- |
| `feat:`     | 新功能         | `feat: 新增「导出检查结果到 Excel」`  |
| `fix:`      | 修 bug       | `fix: 修复子装配参考配置切换失败`       |
| `docs:`     | 只改文档        | `docs: 补充安装说明`             |
| `refactor:` | 重构，行为不变     | `refactor: 拆分 PartScanner` |
| `chore:`    | 杂活（改版本号、依赖） | `chore: 版本号升到 1.0.1`       |


一句话说清「改了什么、为什么改」，别写「更新」「修改」这种看了等于没看的。

### 8.7 第 ⑥⑦ 步：重新打包

```powershell
New-Item -ItemType Directory -Path "D:\SWAddin\发布\convenient工具箱-v1.0.1" -Force
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\ConvenientToolbox.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.1\"
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\SolidWorks.Interop.*.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.1\"
Copy-Item "D:\SWAddin\ConvenientToolbox\bin\x64\Release\solidworkstools.dll" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.1\"
Copy-Item "D:\SWAddin\ConvenientToolbox\release\*" -Destination "D:\SWAddin\发布\convenient工具箱-v1.0.1\" -Force
Compress-Archive -Path "D:\SWAddin\发布\convenient工具箱-v1.0.1\*" -DestinationPath "D:\SWAddin\发布\convenient-toolbox-v1.0.1.zip" -Force
```

> 也可以把 5.3~5.6 这段存成一个 `打包.ps1` 放桌面，每次改个版本号双击运行。属于可选优化。

### 8.8 第 ⑧ 步：发新 Release

和第 6 节完全一样，只是：

- tag 填 `v1.0.1`（**必须是新的，不能重复用 v1.0.0**）；
- 标题 `v1.0.1 修复子装配窗口未关闭`；
- 说明里写清「本次修了什么」和「升级方法」；
- 挂上新的 zip。

**升级说明模板**（给已经装过旧版的人看）：

```markdown
## 升级方法
1. 关闭 SolidWorks
2. 下载本页的 zip，解压
3. 用新文件**覆盖**旧安装目录里的同名文件
4. 重新运行一次 `注册插件.bat`（以管理员身份）
5. 启动 SolidWorks
```

> 第 4 步很多人会漏。只覆盖 DLL 不重新注册，SolidWorks 有时仍加载旧缓存，
> 就会出现「装了新版但功能没变」。

### 8.9 只改了文档，要不要发 Release？

不用。`git push` 上去，GitHub 上 README 立刻更新。Release 只在 **DLL 变了** 的时候发。

### 8.10 出错了怎么回退

| 场景 | 命令 | 说明 |
|---|---|---|
| 改乱了某个文件，想丢弃**未提交**的修改 | `git restore 文件名` | 回到上次提交的样子，**改动会丢** |
| `git add` 错了，想撤回暂存 | `git restore --staged 文件名` | 只移出暂存区，文件内容不变 |
| 刚提交完发现漏了东西 | 补上文件后 `git commit --amend -m "新说明"` | 改写最后一次提交（**还没 push 才能用**） |
| 想撤销最近一次提交，但保留改动 | `git reset --soft HEAD~1` | 提交没了，改动还在工作区 |
| 已经 push 了，想撤销 | `git revert 提交编号` | 生成一个「反向提交」，安全，不改历史 |
| 想看历史 | `git log --oneline` | 一行一条，按 `q` 退出 |
| 想看某次提交改了什么 | `git show 提交编号` | |

> **铁律**：已经 push 到 GitHub 的提交，不要用 `git reset` 强推（`push --force`）。
> 用 `git revert`。强推会改写历史，以后自己都会晕。

---

## 9. 小白避坑清单

### 9.1 Git 环境类

| 现象 | 原因 | 解决 |
|---|---|---|
| `git : 无法将"git"项识别为...` | 没装 / 没进 PATH / 装完没重开终端 | 重装 Git 并选「Git from the command line...」；**重开终端** |
| 右键没有「Git Bash Here」 | Win11 折叠了右键菜单 / 安装时没勾 | 点「显示更多选项」；或按本文用「在终端中打开」 |
| `git config` 提示 `--global` 不认 | 写成了中文破折号 `——global` | 用英文两个减号 `--` |
| 中文提交信息乱码 | 终端编码不对 | 用 `chcp 65001` 切 UTF-8；或提交信息先用英文 |
| `fatal: not a git repository` | 当前目录不是项目根目录（跑到 bin 或 C 盘去了） | `cd D:\SWAddin\ConvenientToolbox` 再执行 |
| 每次操作都要输密码 | 没记住凭据 | `git config --global credential.helper manager` |

### 9.2 提交类

| 现象 | 原因 | 解决 |
|---|---|---|
| `Please tell me who you are` | 没配 user.name/email | 回第 2 节 |
| `nothing to commit, working tree clean` | 没改动，或改动已被提交 | 正常。改点东西再看 |
| 提交里混进了 `bin/` `obj/` | `.gitignore` 没生效 | 见 9.3 |
| `warning: LF will be replaced by CRLF` | 换行符转换提示 | 忽略，不是错误 |
| 提交了几十个 `.dll` | 同上 | 见 9.3 |
| `.gitignore` 不生效 | 文件名变成了 `.gitignore.txt` | 回第 3.4 节改名 |

### 9.3 已经误提交了 bin/obj 怎么救

`.gitignore` 只对**还没被跟踪**的文件生效。已经提交过的，要先让 Git「忘掉」它们：

```powershell
# 1) 从 Git 的跟踪列表里移除（不删本地文件！）
git rm -r --cached bin obj .vs

# 2) 确认 .gitignore 里确实写了 bin/ obj/
Get-Content .gitignore | Select-String "bin/","obj/"

# 3) 提交这次「移除」
git commit -m "chore: 停止跟踪编译产物 bin/obj"

# 4) 推送
git push
```

> `--cached` 是关键：只从 Git 里删记录，**你本地的 DLL 一个都不会少**。
> 不加 `--cached` 会真的把文件夹删掉，别手滑。

### 9.4 推送 / 认证类

| 现象 | 原因 | 解决 |
|---|---|---|
| `Support for password authentication was removed` | 用了账号密码 | 改用 PAT（4.10） |
| `Authentication failed` 反复弹窗 | 存的旧凭据错了 | 控制面板 → 凭据管理器 → Windows 凭据 → 删掉 `git:https://github.com` → 重新 push |
| `! [rejected] ... (fetch first)` | GitHub 上有你本地没有的提交 | `git pull origin main --allow-unrelated-histories` → 解决冲突 → `git push` |
| `src refspec main does not match any` | 一次都没 commit，或分支叫 master | `git commit` 后 `git branch -M main` |
| `remote origin already exists` | 加过两次（常见：第一次把带 `你的GitHub用户名` 占位符的原句直接敲进去了） | 别用 `add`，用 `git remote set-url origin 正确地址` **覆盖** |
| `Could not resolve host: github.com` | 网络/DNS | 换网络（手机热点）；`ipconfig /flushdns` |
| `OpenSSL SSL_read: Connection was reset` | 网络不稳 / 被墙 | 重试 2~3 次；公司网可能要代理 |
| `schannel: next InitializeSecurityContext failed: CRYPT_E_NO_REVOCATION_CHECK (0x80092012)` | Windows 自带的 schannel 去查证书吊销列表，连不上服务器（公司网/代理/防火墙都可能导致），Git 直接判失败 | 见下方「9.4.1」两条命令 |
| `RPC failed; HTTP 413` / `early EOF` | 一次推的东西太大（把 bin 传了） | 先按 9.3 清理；再 `git config --global http.postBuffer 524288000` |
| push 很慢 / 卡住 | 网络 | 耐心等；或换网络 |

#### 9.4.1 `CRYPT_E_NO_REVOCATION_CHECK` 怎么修（Windows 专属）

这不是账号问题、也不是代码问题，是 **Git for Windows 默认用的 schannel（Windows 原生 TLS）在联网查证书吊销状态时超时**。
按顺序试，第一条能过就不用第二条：

```powershell
# 方案一：保留 schannel，但不强制查吊销列表（最轻量，改一行就完事）
git config --global http.schannelCheckRevoke false
git push -u origin main
```

```powershell
# 方案二：换成 Git 自带的 OpenSSL 后端，彻底绕开 schannel
git config --global http.sslBackend openssl
git push -u origin main
```

> 两条都**不会降低安全性到危险程度**：证书本身仍然验，只是不查「这张证书有没有被提前吊销」。
> 个人项目推到 GitHub 完全够用。
>
> **实测结论（2026-12-02）**：本机 Windows 11 上方案一无效，同一报错复现；
> 方案二（换 openssl 后端）才通。所以别在方案一上纠缠，一次不通立刻上方案二。

**方案二的三个后续报错**

| 新报错 | 原因 | 解决 |
|---|---|---|
| `SSL certificate problem: unable to get local issuer certificate` | openssl 后端找不到根证书包。**装到用户目录的 Git（如 winget 默认安装）里没有 `mingw64\ssl\certs\` 这个目录**，真实文件在 `usr\ssl\certs\` 下 | 先用下面的命令查出真实路径，再 `git config --global http.sslCAInfo "查到的路径"` |
| `error:1408F10B:SSL routines:ssl3_get_record:wrong version number` | 你开着代理（如 Clash/V2Ray），git 走了 HTTP 代理去连 HTTPS | `git config --global --unset http.proxy`，或把代理软件切「系统代理/TUN」模式后重试 |
| 仍然 `CRYPT_E_NO_REVOCATION_CHECK` | 配置没生效（写到了别的 scope） | `git config --global --get http.sslBackend` 确认输出 `openssl`；不是就重设 |

**先查真实路径**（Git 装在哪都适用，PowerShell 里跑）：

```powershell
Get-ChildItem "C:\Users\$env:USERNAME\AppData\Local\Programs\Git","C:\Program Files\Git" -Recurse -Filter "ca-bundle.crt" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName
```

会输出一行真路径，把它填进下面这条（**用正斜杠 `/`，省得反斜杠被吃掉**）：

```powershell
git config --global http.sslCAInfo "C:/Users/win/AppData/Local/Programs/Git/usr/ssl/certs/ca-bundle.crt"
git push -u origin main
```

> **实测（2026-12-02 本机）**：Git 2.56.1 用 winget 装到了 `C:\Users\win\AppData\Local\Programs\Git`，
> 该目录下**只有** `usr\ssl\certs\ca-bundle.crt`，没有 `mingw64\ssl\certs\`。
> 这就是 openssl 后端报 `unable to get local issuer certificate` 的原因 —— 不是证书过期、不是网络问题。
>
> **但本机最终不是这个原因**：路径指对之后仍然报同一个错，真凶是 hosts 被加速器劫持了，
> 见下面 9.4.2。**先跑 9.4.2 那条 `Resolve-DnsName` 再动 CA 路径，能省一轮折腾。**

**方案三（兜底）：改用 SSH，彻底不碰 HTTPS 和证书**

如果 HTTPS 这条路怎么都不通，换 SSH 只需要做一次：

```powershell
# 1) 生成密钥（一路回车，不设密码）
ssh-keygen -t ed25519 -C "你的邮箱"

# 2) 打印公钥，整段复制（从 ssh-ed25519 开始到最后）
Get-Content "$HOME\.ssh\id_ed25519.pub"
```

3. 浏览器打开 GitHub → 头像 → **Settings** → **SSH and GPG keys** → **New SSH key** → 粘贴 → Add SSH key；
4. 回终端：

```powershell
ssh -T git@github.com
git remote set-url origin git@github.com:你的用户名/convenient-toolbox.git
git push -u origin main
```

第 4 步第一条会问 `Are you sure you want to continue connecting?` → 输 `yes` 回车；
看到 `Hi 用户名! You've successfully authenticated` 就说明通了。

> ❌ 不要用 `git config --global http.sslVerify false` —— 那是**完全不验证书**，
> 会把「网站被中间人替换」也一起放过去。只在临时排查时用，用完立刻删掉：
> `git config --global --unset http.sslVerify`
>
> 改完想看当前是什么设置：`git config --global --get http.schannelCheckRevoke` / `--get http.sslBackend`。

#### 9.4.2 真正的根因：hosts 把 github.com 指到了本机（Watt Toolkit / Steam++ 加速器）

如果 `sslCAInfo` 指对了路径、**仍然**报 `unable to get local issuer certificate (20)`，
那就不是证书包的问题，而是**你连的根本不是 GitHub 的服务器**。

一条命令就能验出来：

```powershell
Resolve-DnsName github.com -Type A
```

- 正常应该返回 GitHub 的真实 IP（`20.x.x.x` / `140.82.x.x` / `57.155.x.x` 之类）；
- 如果返回 **`127.0.0.1`**，说明域名被 hosts 劫持到本机了。

再看是谁在本机 443 端口上冒充 GitHub：

```powershell
Get-NetTCPConnection -LocalPort 443 -State Listen |
  ForEach-Object { Get-Process -Id $_.OwningProcess } | Select-Object Id,ProcessName,Path
```

本机实测输出 `Steam++.Accelerator`（Watt Toolkit，原来的 Steam++ 加速器）。
它做的是「hosts 指向本机 + 本地反向代理 + 自签证书替换」，所以服务器出示的证书是：

```
Subject : CN=github.com
Issuer  : C=CN, O=BeyondDimension, OU=Technical Department, CN=SteamTools Certificate
```

Git 自带的 120 张 Mozilla 根证书里当然没有这张，于是必然报「找不到签发者」。
这跟 Git 版本、网络、账号**全都无关**，换 schannel 也一样失败（schannel 还会额外报吊销检查那一条）。

**两条路，选一条**

| 方案 | 做法 | 适合 |
|---|---|---|
| A. 保留加速器（推荐） | 把 SteamTools 根证书**并入** Git 的 CA 包，让 openssl 认它 | 直连 GitHub 很慢 / 需要加速 |
| B. 关掉加速器 | Watt Toolkit 托盘右键 → 停止加速 → hosts 自动还原 → 直接 push | 直连就能通 |

**方案 A：把加速器根证书加进 Git 信任列表**（本机已按此配置完成）

```powershell
# 1) 建目录
New-Item -ItemType Directory -Path "$HOME\.git-ca" -Force | Out-Null

# 2) 从 Windows 受信任根里导出 SteamTools 证书为 PEM
$cert = Get-ChildItem Cert:\LocalMachine\Root, Cert:\CurrentUser\Root |
        Where-Object { $_.Subject -match 'SteamTools' } | Select-Object -First 1
$b64  = [Convert]::ToBase64String($cert.RawData, 'InsertLineBreaks')
$pem  = "-----BEGIN CERTIFICATE-----`n$b64`n-----END CERTIFICATE-----`n"
[IO.File]::WriteAllText("$HOME\.git-ca\steamtools-root.pem", $pem, (New-Object Text.UTF8Encoding($false)))

# 3) 合成 CA 包 = Git 自带的 120 张 + SteamTools 这一张
$orig = "C:\Users\win\AppData\Local\Programs\Git\usr\ssl\certs\ca-bundle.crt"   # 换成 9.4.1 查到的真路径
$out  = "$HOME\.git-ca\ca-bundle.crt"
[IO.File]::WriteAllText($out, ([IO.File]::ReadAllText($orig).TrimEnd() + "`n`n" + $pem), (New-Object Text.UTF8Encoding($false)))

# 4) 让 git 用这个合并包
git config --global http.sslCAInfo "$HOME/.git-ca/ca-bundle.crt"
```

验证（只读，不改仓库）：

```powershell
git ls-remote --heads origin
```

`exit code 0` + 无输出 = 仓库是空的，但**握手已通过**。然后正常 `git push -u origin main` 即可。

> 这个合并包同时含 Mozilla 的 120 张根证书和 SteamTools 一张，
> 所以**开不开加速器都能用**：关掉加速器后 github.com 解析回真实 IP，
> 走的是 DigiCert 那张，同样在包里。
>
> ⚠️ 不要删 `C:\Users\win\.git-ca\` 这个目录，删了 Git 又会报同样的错。
> 卸载重装 Git 后，`http.sslCAInfo` 这条配置还在，包也还在，不用重配。

**方案 B：关加速器**

关掉后 hosts 会被加速器自己还原（它就是靠 hosts 生效的）。如果加速器是异常退出的，hosts 里会残留
一大片 `127.0.0.1 github.com` 之类的行，需要手动清理或重启加速器让它还原。

**怎么一眼认出「被 hosts 劫持」**

| 现象 | 含义 |
|---|---|
| `Resolve-DnsName github.com` 返回 `127.0.0.1` / `0.0.0.0` | hosts 被动过 |
| `C:\Windows\System32\drivers\etc\hosts` 里有一大段 `127.0.0.1 xxx.com` | 加速器 / 「GitHub 加速 hosts」脚本干的 |
| 证书 Issuer 不是 DigiCert / Sectigo 而是某个中文公司名 | 被中间人替换（加速器、公司网关、杀软 HTTPS 扫描） |
| 换 schannel、换 openssl、换 CA 路径**全都报同一个错** | 基本可以确定是中间人，而不是 Git 配置 |

### 9.5 GitHub 网页类

| 现象 | 原因 | 解决 |
|---|---|---|
| 建库后推送被拒 | 建库时勾了 Add README/.gitignore | 见 9.4 的 `rejected` 行 |
| Release 别人打开 404 | 仓库是 Private | Settings → 最底 Danger Zone → Change visibility → Public |
| Release 里只有 Source code，没有我的 zip | 忘了在 Attach binaries 里拖文件 | 编辑该 Release → 重新拖入 → Update release |
| 上传 zip 报错 | 单个文件 > 2GB（免费账号限制） | 正常不会遇到；拆包或压缩 |
| tag 已存在，建不了 | 上次用了同名 tag | 用新版本号；或先删旧 tag（Releases 页面点 tag → Delete） |

### 9.6 插件安装类（发出去以后同事反馈的问题）

| 现象 | 原因 | 解决 |
|---|---|---|
| 工具→插件里找不到 | 注册时不是管理员 / 文件夹被移动 | 重新以管理员运行 `注册插件.bat` |
| 提示「加载加载项时出错」 | 注册表里的 DLL 路径失效（文件夹被移动/删除） | 重新注册 |
| `注册插件.bat` 一闪而过 | 路径含特殊字符 / 被杀软拦 | 换纯英文路径；关杀软；在终端里手动运行看报错 |
| regasm 报「拒绝访问」(0x80070005) | 不是管理员 / SW 正在运行 | 管理员运行 + 关闭 SW |
| regasm 报「文件被占用」 | SolidWorks 还开着 | 完全退出 SW |
| 注册成功但 SW 里没有 | 用了 32 位 regasm | 必须用 `Framework64` 下的（bat 已处理） |
| 升级后功能没变 | 没重新注册 / 注册到了另一个目录 | 覆盖 DLL 后重新运行 `注册插件.bat` |
| 插件图标是空白 | `solidworkstools.dll` 没一起复制 | 检查安装目录是否 8 个文件齐全 |

---

## 10. 一页纸检查清单

### 首次发布

- [ ] `git --version` 有输出
- [ ] `user.name` / `user.email` 已配（`git config --global --list` 能看到）
- [ ] 项目根目录有 `.gitignore`，**不是** `.gitignore.txt`
- [ ] `git status` 里没有 `bin/` `obj/` `.vs/`
- [ ] `git commit` 成功，有 `files changed`
- [ ] GitHub 仓库已建（**Public**，没勾 README）
- [ ] `git push -u origin main` 成功，网页能看到文件
- [ ] Release 配置 + x64 编译成功（0 错误）
- [ ] 打包目录里 **8 个文件**齐全
- [ ] zip 已生成，命名带版本号
- [ ] **自己解压测过一遍**（注册 → 启用 → 卸载）
- [ ] Release 已发布，Assets 里有 zip
- [ ] 隐身窗口能下载

### 每次迭代

- [ ] 退出 SW → Release 编译 → SW 实测通过
- [ ] `AssemblyInfo.cs` 版本号已改
- [ ] `git status` 确认没混进 bin/obj
- [ ] `git add .` → `git commit -m "..."` → `git push`
- [ ] 重新打包 zip（新版本号）
- [ ] 新建 Release（新 tag），挂新 zip
- [ ] 升级说明里写了「要重新运行注册插件.bat」

---

## 附录 A：.gitignore 全文

> 文件位置：`D:\SWAddin\ConvenientToolbox\.gitignore`
> 编码：UTF-8（纯 ASCII 内容，任何编辑器都不会乱）

```gitignore
# ============================================================
# convenient工具箱 —— SolidWorks 插件专用 .gitignore
#
# 作用：告诉 Git「这些文件不要上传」。
# 原则：只传「人写的」源码和文档，不传「机器生成的」编译产物。
# ============================================================

# ---------- 1. Visual Studio 的临时文件 ----------
# .vs 是 VS 记住的窗口布局、打开过哪些文件，纯个人习惯，换台电脑就没用
.vs/
*.suo
*.user
*.userosscache
*.sln.docstates
*.csproj.user

# ---------- 2. 编译产物（最重要） ----------
# bin = 编译出来的 dll；obj = 编译中间文件
# 这两个文件夹体积大、每次编译都变，传上去只会让仓库变胖、冲突不断
bin/
obj/
[Bb]in/
[Oo]bj/

# 各种编译出来的二进制文件
*.dll
*.pdb
*.tlb
*.exe
*.cache
*.obj
*.ilk
*.exp
*.lib

# ---------- 3. 打包与发布目录 ----------
# 这是给你自己打包 Release 用的工作目录，不是源码
发布/
打包/
dist/
publish/
*.zip
*.rar
*.7z

# ---------- 4. 插件运行时生成的诊断文件 ----------
# 「一键生成配置」等操作会在桌面/程序目录写诊断文本，属于运行痕迹
ConvenientToolbox-*.txt
ConvenientToolbox-*.log

# ---------- 5. 系统与编辑器杂项 ----------
Thumbs.db
desktop.ini
.DS_Store
*.swp
*~

# ---------- 6. 本地私人配置 ----------
# 白名单等本地设置（如果你的插件把配置存在程序目录，也会被这条挡住）
*.local
whitelist.txt
```

**每条规则的用途**

| 规则 | 挡住什么 |
|---|---|
| `.vs/` | VS 的窗口布局、打开记录 |
| `bin/` `obj/` | 编译输出与中间文件（**最关键**） |
| `*.dll` `*.pdb` `*.tlb` | 编译产生的二进制 |
| `发布/` `*.zip` | 打包目录和安装包（安装包走 Release） |
| `ConvenientToolbox-*.txt` | 插件运行时写的诊断文本 |
| `Thumbs.db` `desktop.ini` | Windows 自动生成 |
| `whitelist.txt` | 各人机器上的白名单设置 |

---

## 附录 B：注册/卸载 bat 说明与全文

### B.1 这两个文件是干嘛的

| 文件 | 作用 | 什么时候用 |
|---|---|---|
| `注册插件.bat` | 调用 `RegAsm.exe` 把 DLL 登记进注册表 | 首次安装、覆盖升级后、路径变动后 |
| `卸载插件.bat` | 从注册表注销 | 不想用了、要彻底重装、排错 |

**原理**：插件代码里写了 `[ComRegisterFunction]`，所以 `RegAsm` 一执行，
它会自动往注册表补上 SolidWorks 需要的两条记录：

```
HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{8B7E4C2A-...}     ← 告诉 SW「有这么一个插件」
HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{8B7E4C2A-...} ← 告诉 SW「启动时加载它」
```

所以**不需要手动导入 .reg 文件**。

### B.2 三个必须知道的注意点

1. **必须「以管理员身份运行」** —— 写 `HKLM` 需要管理员权限，否则报「拒绝访问」。
   右键 bat → 「以管理员身份运行」→ 弹窗点「是」。
2. **必须先完全退出 SolidWorks** —— DLL 被占用时注册会失败。bat 里会检测并提示，但别指望它替你关。
3. **这两个 bat 是 GBK 编码**（中文 Windows 的 ANSI 编码），这是为了让 cmd 正确显示中文。
   - ✅ 用**记事本**打开修改会自动保持 GBK，没问题；
   - ❌ 不要用 VS Code 打开后直接保存（会变成 UTF-8，中文全乱）；
   - ❌ 不要从本文档里复制粘贴内容去重建 bat（本文档是 UTF-8）。
   - 直接用仓库 `release\` 目录里的原文件。

### B.3 `注册插件.bat` 全文

> 位置：`D:\SWAddin\ConvenientToolbox\release\注册插件.bat`

```bat
@echo off
chcp 936 >nul
setlocal
title convenient工具箱 - 注册插件

rem ============================================================
rem  注册插件.bat
rem
rem  作用：把这个文件夹里的 ConvenientToolbox.dll 登记到 Windows 注册表，
rem        让 SolidWorks 启动时能「找到」并「加载」这个插件。
rem
rem  用法：右键本文件 → 以管理员身份运行（必须管理员，否则写注册表被拒）
rem
rem  原理：调用 .NET 自带的 RegAsm.exe。插件代码里写了 [ComRegisterFunction]，
rem        RegAsm 一执行，它会自动补上 SolidWorks 需要的两条注册表记录：
rem          HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{GUID}
rem          HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{GUID}
rem        所以不需要手动导入 .reg 文件。
rem ============================================================

cd /d "%~dp0"

rem 插件入口类的 GUID，必须和 Addin\SwAddin.cs 里的 [Guid("...")] 一致
set "ADDIN_GUID={8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94}"

echo ==========================================================
echo    convenient工具箱 —— 插件注册
echo ==========================================================
echo.

rem ---------- 检查 1：是不是管理员 ----------
rem net session 命令只有管理员能执行成功，用它当"权限探针"最省事
rem 两个探针：net session 需要 Server 服务在跑；fltmc 是备用，两个都不行才算没权限
set "IS_ADMIN=0"
net session >nul 2>&1 && set "IS_ADMIN=1"
if "%IS_ADMIN%"=="0" (
    fltmc >nul 2>&1 && set "IS_ADMIN=1"
)
if "%IS_ADMIN%"=="0" (
    echo [失败] 当前不是管理员权限，无法写注册表。
    echo.
    echo        请这样做：
    echo        1. 关闭本窗口
    echo        2. 在「注册插件.bat」上点右键
    echo        3. 选「以管理员身份运行」
    echo        4. 弹窗点「是」
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 2：DLL 在不在 ----------
if not exist "%~dp0ConvenientToolbox.dll" (
    echo [失败] 本文件夹里找不到 ConvenientToolbox.dll
    echo.
    echo        请确认：本 bat 必须和 ConvenientToolbox.dll 放在同一个文件夹里。
    echo        当前文件夹：%~dp0
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 3：找 64 位 RegAsm ----------
rem 插件是 x64 的，必须用 Framework64 里的 RegAsm。
rem 用 32 位那个会注册到 WOW6432Node，SolidWorks（64 位）照样找不到插件。
set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
if not exist "%REGASM%" (
    echo [失败] 找不到 RegAsm.exe：
    echo        %REGASM%
    echo.
    echo        说明本机没装 .NET Framework 4.x。
    echo        解决：去微软官网下载「.NET Framework 4.8 运行时」装上，再重跑本文件。
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 4：SolidWorks 必须已关闭 ----------
rem DLL 被 SolidWorks 占用时，注册会报「拒绝访问」或「文件被占用」
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="1" (
    echo [注意] 检测到 SolidWorks 正在运行。
    echo        注册会替换 DLL 的登记信息，运行中的 SolidWorks 可能锁住文件导致失败。
    echo        建议先完全退出 SolidWorks（不是最小化），再运行本文件。
    echo.
    choice /c YN /m "仍然继续注册吗"
    if errorlevel 2 (
        echo 已取消。
        pause
        exit /b 1
    )
)

echo.
echo 正在注册：%~dp0ConvenientToolbox.dll
echo.

"%REGASM%" "%~dp0ConvenientToolbox.dll" /codebase /tlb
if errorlevel 1 (
    echo.
    echo [失败] 注册没有成功，错误码：%errorlevel%
    echo.
    echo        常见原因和解决：
    echo        1. SolidWorks 还开着       - 完全退出 SolidWorks 后重试
    echo        2. 没以管理员身份运行      - 右键「以管理员身份运行」
    echo        3. 被杀毒软件拦截          - 暂时关闭 360/火绒，或加入白名单
    echo        4. 文件路径含特殊字符      - 换到 D:\SWAddin\ 这类纯英文路径重试
    echo        5. .NET Framework 缺失     - 安装 .NET Framework 4.8
    echo.
    pause
    exit /b 1
)

echo.
echo ==========================================================
echo    [成功] 插件已注册
echo ==========================================================
echo.

rem ---------- 验证：注册表里真有这条记录吗 ----------
rem RegAsm 返回 0 不等于 SolidWorks 一定能看到插件：写 HKLM 失败会被插件里的
rem [ComRegisterFunction] 吞掉。所以再查一次注册表，查得到才算真的成。
reg query "HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%" >nul 2>&1
if errorlevel 1 (
    echo [警告] 注册表里没查到插件记录，SolidWorks 的插件列表里可能看不到它。
    echo        请确认是以管理员身份运行；仍不行就把本窗口截图发给开发者。
    echo.
    pause
    exit /b 1
)
echo    注册表记录已确认：HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%
echo.
echo    接下来这样做：
echo    1. 启动 SolidWorks
echo    2. 顶部菜单「工具」→「插件」
echo    3. 在列表里找到「convenient工具箱」，把「活动插件」和「启动」两列都打勾
echo    4. 点「确定」
echo    5. SolidWorks 顶部多出一个「convenient工具箱」选项卡
echo.
echo    如果第 3 步列表里没有它，看旁边的「安装说明.txt」。
echo.
pause
endlocal
```


### B.4 `卸载插件.bat` 全文

> 位置：`D:\SWAddin\ConvenientToolbox\release\卸载插件.bat`

```bat
@echo off
chcp 936 >nul
setlocal
title convenient工具箱 - 卸载插件

rem ============================================================
rem  卸载插件.bat
rem
rem  作用：把插件从 Windows 注册表里「注销」，让 SolidWorks 不再加载它。
rem        只动注册表，不删除任何文件（dll 还在，以后想用重新注册即可）。
rem
rem  用法：右键 → 以管理员身份运行（必须管理员）
rem
rem  什么时候用：
rem    · 换新版本之前想彻底清干净
rem    · 插件报「加载失败」想重装
rem    · 不想用了，要从 SolidWorks 插件列表里彻底消失
rem ============================================================

cd /d "%~dp0"

echo ==========================================================
echo    convenient工具箱 —— 插件卸载
echo ==========================================================
echo.

rem 插件入口类的 GUID。卸载时要用它去删注册表两条记录。
rem 这个值必须和 Addin\SwAddin.cs 里的 [Guid("...")] 完全一致，改代码后这里也要改。
set "ADDIN_GUID={8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94}"

rem ---------- 检查：管理员 ----------
net session >nul 2>&1
if errorlevel 1 (
    echo [失败] 当前不是管理员权限，无法改注册表。
    echo        请关闭本窗口，在「卸载插件.bat」上点右键 →「以管理员身份运行」。
    echo.
    pause
    exit /b 1
)

rem ---------- 检查：SolidWorks 必须已关闭 ----------
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="1" (
    echo [注意] 检测到 SolidWorks 正在运行。
    echo        请先完全退出 SolidWorks，否则注销可能失败。
    echo.
    choice /c YN /m "已经关闭了吗，继续"
    if errorlevel 2 (
        echo 已取消。请关闭 SolidWorks 后重跑。
        pause
        exit /b 1
    )
)

set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
set "DLL=%~dp0ConvenientToolbox.dll"

echo.
if exist "%DLL%" (
    echo 正在注销：%DLL%
    "%REGASM%" "%DLL%" /unregister
    if errorlevel 1 (
        echo [提示] RegAsm 注销返回了错误码 %errorlevel%，继续清理注册表残留。
    )
) else (
    echo [提示] 本文件夹里没有 ConvenientToolbox.dll。
    echo        跳过 RegAsm 步骤，直接清理注册表残留。
)

rem ---------- 兜底：手动删掉两条注册表记录 ----------
rem 为什么还要手动删？dll 被删掉/移动过时，RegAsm 找不到文件就没法注销，
rem 但注册表里的记录还在，SolidWorks 启动时会一直报「找不到插件」。
echo.
echo 正在清理注册表残留...
reg delete "HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%" /f >nul 2>&1
reg delete "HKCU\Software\SolidWorks\AddInsStartup\%ADDIN_GUID%" /f >nul 2>&1

echo.
echo ==========================================================
echo    [完成] 插件已从注册表移除
echo ==========================================================
echo.
echo    说明：
echo    · dll 文件没有被删除，还在本文件夹里
echo    · 重新启动 SolidWorks，「工具」→「插件」列表里就没有它了
echo    · 以后想恢复：重新运行「注册插件.bat」即可
echo.
pause
endlocal
```

### B.5 关键行解释

| 行 | 意思 |
|---|---|
| `chcp 936` | 把终端编码切成 GBK，中文才不会乱码 |
| `cd /d "%~dp0"` | 切到 bat 自己所在的目录（`%~dp0` = 本文件路径，结尾带 `\`） |
| `net session >nul 2>&1` | 只有管理员能执行成功，用它判断权限（需要 Server 服务在跑） |
| `fltmc >nul 2>&1` | 备用的权限探针：Server 服务被关掉时 `net session` 会误判，用 `fltmc` 兜底 |
| `if errorlevel 1` | 上一条命令返回码 ≥1 = 失败 |
| `Framework64` | 64 位 RegAsm。用 32 位那个会把插件注册进 `WOW6432Node`，64 位 SolidWorks 照样找不到 |
| `/codebase` | 告诉注册表「DLL 就在这个路径」，不复制到 GAC |
| `/tlb` | 顺便生成类型库（SolidWorks 用得到） |
| `/unregister` | 反向操作，注销 |
| `reg query ... >nul 2>&1` | 注册完回查一次，**查得到才算真成功**（RegAsm 返回 0 不代表 HKLM 写进去了） |
| `reg delete ... /f` | 强制删注册表项，用来清理 RegAsm 没能清掉的残留 |

---

## 附录 C：README.md

`README.md` 已经放在仓库根目录，GitHub 打开仓库首页时自动显示它。
内容包含：插件简介、功能表、环境要求、安装步骤、使用说明、常见问题、从源码编译、目录结构。

完整内容见仓库文件 `README.md`（约 230 行）。改它不需要重新发 Release，
`git push` 之后网页立刻更新。

---

## 附：本文档涉及的文件清单

| 文件 | 位置 | 作用 | 是否进仓库 |
|---|---|---|---|
| `.gitignore` | 项目根目录 | 挡住编译产物 | ✅ 要 |
| `README.md` | 项目根目录 | GitHub 首页说明 | ✅ 要 |
| `注册插件.bat` | `release\` | 安装用 | ✅ 要（打 zip 时用） |
| `卸载插件.bat` | `release\` | 卸载用 | ✅ 要 |
| `安装说明.txt` | `release\` | 随 zip 给用户看的说明 | ✅ 要 |
| `convenient-toolbox-vX.X.X.zip` | `D:\SWAddin\发布\` | 安装包 | ❌ 不进仓库，进 Release |
