# CI 通

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/logo.png">
    <img src="Assets/Applogo/black.png" width="144" alt="CI 通 Logo">
  </picture>
</p>

<p align="center">
  <strong>连接不同教学应用的插件生态协同工具</strong>
</p>

<p align="center">
  <a href="https://github.com/HelloBang-Dev/CITong/releases">
    <img src="https://img.shields.io/github/v/release/HelloBang-Dev/CITong" alt="Release">
  </a>
  <a href="https://github.com/HelloBang-Dev/CITong/blob/main/LICENSE">
    <img src="https://img.shields.io/github/license/HelloBang-Dev/CITong" alt="License">
  </a>
  <a href="https://github.com/HelloBang-Dev/CITong/issues">
    <img src="https://img.shields.io/github/issues/HelloBang-Dev/CITong" alt="Issues">
  </a>
</p>

CI 通是面向班级教学场景的课堂联动工具，可让 SmartTeachPen 读取并联动 ClassIsland 的插件，实现不同应用共享插件生态、协同使用。

通过统一的联动机制，CI 通能够在课堂状态、课程信息、教学组件和插件能力之间建立连接，减少教师在不同软件之间反复切换和手动配置的操作。

## 功能特性

- **插件生态联动**：让 SmartTeachPen 读取并使用 ClassIsland 插件能力
- **跨应用协同**：实现不同教学应用之间的插件互通与状态同步
- **课堂状态感知**：根据课程、上下课和班级状态自动联动相关功能
- **统一配置管理**：集中管理联动规则、插件映射和运行参数
- **轻量运行**：面向教室电脑和低配教学设备优化资源占用
- **可扩展接口**：支持后续接入更多教学软件与课堂组件

## 适用场景

- 课堂开始、结束或课程切换时自动触发教学工具
- SmartTeachPen 与 ClassIsland 插件之间的状态同步
- 班级信息、课程信息和教学组件的联动展示
- 多软件协同授课，减少重复操作

## 截图预览

> 将截图放入 `Assets/Screenshots/` 目录后，取消下面的注释即可。

<!--
<p align="center">
  <img src="Assets/Screenshots/main.png" width="80%" alt="CI 通主界面">
</p>
-->

## 快速开始

### 环境要求

- Windows 10/11
- SmartTeachPen
- ClassIsland
- .NET 8 运行环境

### 下载使用

1. 前往 [Releases](https://github.com/HelloBang-Dev/CITong/releases) 下载最新版本。
2. 解压并运行 CI 通。
3. 在设置中配置 SmartTeachPen、ClassIsland 及插件目录。
4. 启用需要的联动规则。
5. 打开课程或进入课堂状态，即可自动协同运行。

## 从源码构建

### 环境要求

- .NET 8 SDK
- Visual Studio 2022 或 Visual Studio 2026

### 构建步骤

```bash
git clone https://github.com/HelloBang-Dev/CITong.git
cd CITong
dotnet restore
dotnet build
