# 同步 Starward 上游

本仓库的 `main` 用于跟踪原版 Starward，`plus` 是 Starward Plus 的默认分支。Plus 的首个公开提交基于上游 0.19.2，后来已择取部分较新版本的改动。不要假定最新上游全部改动均已合入。

在 Windows 命令行中首次准备：

```powershell
gh repo clone lithiumcarp/Starward-Plus
cd Starward-Plus
git remote add upstream https://github.com/Scighost/Starward.git
git fetch upstream
git switch plus
```

之后更新时，先备份工作并确认没有未提交的改动，再执行：

```powershell
git fetch upstream
git switch plus
git merge upstream/main
```

如果发生冲突，逐项对比 Starward、Plus 的原有行为及数据兼容性，解决后编译并运行相关回归。确认没有把 Plus 的独立身份、数据目录、安装机制和界面改动覆盖后，再提交并推送到自己的 fork。

也可以使用 `gh repo sync lithiumcarp/Starward-Plus --branch main` 更新 fork 的原版跟踪分支。此操作不会自动更新 Plus 分支。请勿使用强制同步覆盖 `plus`，以免丢失增强版提交。

上游发布流程包含原项目专用的自动化任务，本分支不启用这些任务。安装包发布需要单独检查第三方依赖、字体和素材许可。
