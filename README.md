# SSH-Switcher

在 Windows 上为同一台服务器切换 SSH 线路。直连或走中继，终端和 VS Code 始终连接同一个 Host。配合ChatGPT等软件的 SSH 功能使用，实现同一远程服务器多个 SSH 入口的统一管理与手动切换，无需因网络环境变化而反复修改 SSH 配置或重新创建远程项目。

[下载 Windows x64](https://github.com/csg924/SSH-Switcher/releases/download/v1.6.0/SSH-Switcher-v1.6.0-windows-amd64.zip) · 解压后运行 `SSH-Switcher.exe`，确认管理员提示。已内置 sing-box。

## 快速使用

1. 在 `%USERPROFILE%\.ssh\config` 中配置指向同一台服务器的 Host。下面以直连 `lab` 和本地转发 `lab-relay` 为例，按实际情况替换地址、端口、用户名和密钥路径。

   ```sshconfig
   Host lab
       HostName 198.51.100.20
       User dev
       Port 22
       IdentityFile ~/.ssh/lab_ed25519

   Host lab-relay
       HostName 127.0.0.1
       User dev
       Port 22022
       IdentityFile ~/.ssh/lab_ed25519
   ```

2. 首次使用先运行 `ssh lab`，核对主机指纹并登录。
3. 打开 SSH-Switcher，在「出口 SSH」填 `lab`，在「文件 → 入口 SSH」填 `lab-relay`。多个入口每行一个。
4. 启动对应的转发工具，双击 `lab-relay` 接通中继。双击 `lab` 切回直连。绿点表示当前线路，切换后重新连接 `lab` 即可。

右键线路可测速或编辑，右键空白处可新建入口。

## PowerShell

在程序目录执行。

```powershell
.\SSH-Switcher.exe status
.\SSH-Switcher.exe use lab-relay
.\SSH-Switcher.exe use lab
```
