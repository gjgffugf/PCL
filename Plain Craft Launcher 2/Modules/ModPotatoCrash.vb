Imports System.IO

Public Module ModPotatoCrash

    Public Const CodeUnknown As String = "PT-9999"

    Public Function BuildDependencySearchUrl(ModName As String) As String
        If String.IsNullOrWhiteSpace(ModName) Then Return "https://modrinth.com/mods"
        Return "https://modrinth.com/mods?q=" & Uri.EscapeDataString(ModName.Trim)
    End Function

    Public Function BuildCurseForgeSearchUrl(ModName As String) As String
        If String.IsNullOrWhiteSpace(ModName) Then Return "https://www.curseforge.com/minecraft/mc-mods"
        Return "https://www.curseforge.com/minecraft/search?search=" & Uri.EscapeDataString(ModName.Trim)
    End Function

    ''' 从 Forge 的缺依赖信息中提取「请求该依赖的主 Mod」名称。
    ''' Forge 典型格式：Mod ID: 'xxx', Requested by: 'yyy', Expected range: ...
    Public Function ExtractMainModName(Lines As IEnumerable(Of String)) As String
        If Lines Is Nothing Then Return Nothing
        For Each Line In Lines
            If Line Is Nothing Then Continue For
            Dim Match = RegularExpressions.Regex.Match(Line, "Requested by:\s*'([^']+)'", RegularExpressions.RegexOptions.IgnoreCase)
            If Match.Success Then Return Match.Groups(1).Value
        Next
        Return Nothing
    End Function

    ''' 从 Forge 的缺依赖信息中提取缺失的依赖 Mod 名称。
    Public Function ExtractDependencyName(Lines As IEnumerable(Of String)) As String
        If Lines Is Nothing Then Return Nothing
        For Each Line In Lines
            If Line Is Nothing Then Continue For
            Dim Match = RegularExpressions.Regex.Match(Line, "Mod ID:\s*'([^']+)'", RegularExpressions.RegexOptions.IgnoreCase)
            If Match.Success Then
                Dim Id = Match.Groups(1).Value
                If Not {"minecraft", "forge", "neoforge", "fabricloader", "java"}.Contains(Id.ToLower) Then Return Id
            End If
        Next
        For Each Line In Lines
            If Line IsNot Nothing AndAlso Line.Trim.Length > 0 Then Return Line.Trim
        Next
        Return Nothing
    End Function

    ''' 在实例的 mods 文件夹中查找名称最接近的 Mod 文件。
    Public Function FindModFile(Instance As McInstance, ModName As String) As String
        Try
            If Instance Is Nothing OrElse String.IsNullOrWhiteSpace(ModName) Then Return Nothing
            Dim ModsFolder As String = Instance.PathIndie & "mods\"
            If Not Directory.Exists(ModsFolder) Then Return Nothing
            Dim Key As String = ModName.Trim.ToLower
            Dim Loose As String = Nothing
            For Each FilePath In Directory.EnumerateFiles(ModsFolder)
                Dim Ext As String = Path.GetExtension(FilePath).ToLower
                If Ext <> ".jar" AndAlso Ext <> ".disabled" AndAlso Ext <> ".old" Then Continue For
                Dim Name As String = Path.GetFileName(FilePath).ToLower
                If Name.Contains(Key) Then Return FilePath
                Dim FlatName = Name.Replace(" ", "").Replace("-", "").Replace("_", "")
                Dim FlatKey = Key.Replace(" ", "").Replace("-", "").Replace("_", "")
                If FlatName.Contains(FlatKey) AndAlso Loose Is Nothing Then Loose = FilePath
            Next
            Return Loose
        Catch ex As Exception
            Logger.Warn(ex, "pcl-potato：查找 Mod 文件失败")
            Return Nothing
        End Try
    End Function

    ''' 移除（禁用）Mod 文件。与 PCL 自带的禁用机制一致：重命名为 .disabled / .old，可逆。
    Public Function DisableModFile(FilePath As String, Optional HardDelete As Boolean = False) As Boolean
        Try
            If String.IsNullOrWhiteSpace(FilePath) Then Return False
            If Not File.Exists(FilePath) Then Return False
            If HardDelete Then
                File.Delete(FilePath)
                Logger.Info($"pcl-potato：已删除 Mod 文件 {FilePath}")
            Else
                Dim NewPath As String = FilePath & If(File.Exists(FilePath & ".old"), ".old", ".disabled")
                If File.Exists(NewPath) Then File.Delete(NewPath)
                File.Move(FilePath, NewPath)
                Logger.Info($"pcl-potato：已禁用 Mod 文件 {NewPath}")
            End If
            Return True
        Catch ex As Exception
            Logger.Warn(ex, "pcl-potato：移除 Mod 文件失败")
            Return False
        End Try
    End Function

    ''' 判断错误代码是否属于显卡 / 驱动分类（4xxx）。
    Public Function IsGraphicsCode(Code As String) As Boolean
        Return Not String.IsNullOrWhiteSpace(Code) AndAlso Code.StartsWith("PT-4")
    End Function

    ''' 显卡类问题的核心原因（弹窗空间不足时使用）。
    Public Function GetGraphicsCoreReason(Code As String) As String
        Select Case Code
            Case "PT-4001"
                Return "显卡不支持所需的 OpenGL 版本"
            Case "PT-4002"
                Return "显卡驱动不支持，无法设置像素格式"
            Case "PT-4003"
                Return "Intel 核显驱动不兼容"
            Case "PT-4004"
                Return "AMD 显卡驱动不兼容"
            Case "PT-4005"
                Return "Nvidia 显卡驱动不兼容"
            Case "PT-4006"
                Return "材质分辨率过高或显卡配置不足"
            Case "PT-8001"
                Return "光影 / 资源包导致 OpenGL 1282 错误"
            Case Else
                Return "显卡或驱动异常"
        End Select
    End Function

    ''' 显卡类问题的核心解决方案（弹窗空间不足时使用）。
    Public Function GetGraphicsCoreSolution(Code As String) As String
        Select Case Code
            Case "PT-4003"
                Return "改用独立显卡启动游戏，或更新 / 回退 Intel 核显驱动"
            Case "PT-4004"
                Return "更新或回退 AMD 显卡驱动后再启动游戏"
            Case "PT-4005"
                Return "更新或回退 Nvidia 显卡驱动后再启动游戏"
            Case "PT-4006"
                Return "移除高清材质，或降低材质分辨率与视距"
            Case "PT-8001"
                Return "移除当前使用的光影或资源包"
            Case Else
                Return "更新显卡驱动到最新版本，或回退到出厂版本后重试"
        End Select
    End Function

End Module
