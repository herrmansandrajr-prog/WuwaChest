using System;
using System.IO;
using System.Windows.Forms;

namespace WuwaChest
{
    // 只管理当前用户启动文件夹中的原版快捷方式。读取状态不会创建或修改启动项。
    internal sealed class StartupShortcut
    {
        internal const string LoginArg = "--startup";
        internal const string NoMouseArg = "--no-mouse";
        const string FileName = "WuwaChest-Original.lnk";
        const string Description = "WuwaChest 原版 · 登录后启动自动领箱助手";
        readonly string folder, exe;

        internal StartupShortcut() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup,
            Environment.SpecialFolderOption.DoNotVerify), Application.ExecutablePath) { }

        internal StartupShortcut(string folder, string exe)
        {
            this.folder = folder;
            this.exe = exe;
        }

        string LinkPath
        {
            get
            {
                if (String.IsNullOrEmpty(folder))
                    throw new IOException("找不到当前用户的启动文件夹。");
                return Path.Combine(folder, FileName);
            }
        }

        dynamic OpenLink()
        {
            Type type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) throw new IOException("无法使用 Windows 快捷方式组件。");
            dynamic shell = Activator.CreateInstance(type);
            return shell.CreateShortcut(LinkPath);
        }

        internal enum Status { Off, On, OtherCopy }

        internal Status Read(out bool allowMouse)
        {
            allowMouse = true;
            if (!File.Exists(LinkPath)) return Status.Off;
            dynamic link = OpenLink();
            string args = link.Arguments;
            if ((string)link.Description != Description ||
                (args != LoginArg && args != LoginArg + " " + NoMouseArg))
                throw new IOException("启动文件夹中已有同名的其他快捷方式，未进行修改。");
            if (!String.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                return Status.OtherCopy;
            allowMouse = args == LoginArg;
            return Status.On;
        }

        // 仅在用户操作开关后调用。移动目录后，显式勾选才会把旧快捷方式指向新位置。
        internal void Set(bool enable, bool allowMouse, bool changeMouseOnly = false)
        {
            bool previousMouse;
            Status previous = Read(out previousMouse);
            if (changeMouseOnly && previous != Status.On)
                throw new IOException("启动项已变化，请重新确认开机自启动设置。");
            if (enable)
            {
                if (!File.Exists(exe)) throw new IOException("找不到助手程序，请先解压到固定目录。");
                Directory.CreateDirectory(folder);
                dynamic link = OpenLink();
                link.TargetPath = exe;
                link.WorkingDirectory = Path.GetDirectoryName(exe);
                link.Arguments = allowMouse ? LoginArg : LoginArg + " " + NoMouseArg;
                link.Description = Description;
                link.Save();
            }
            else if (previous == Status.On)
            {
                File.Delete(LinkPath);
            }
            bool savedMouse;
            Status saved = Read(out savedMouse);
            if (enable ? saved != Status.On || savedMouse != allowMouse : saved != Status.Off)
                throw new IOException("无法确认启动项设置，请检查启动文件夹。");
        }
    }
}
