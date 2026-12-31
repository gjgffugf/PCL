Imports System.IO
Imports System.IO.Compression
Imports Newtonsoft.Json.Linq

''' <summary>
''' pcl-potato：启动前的模组兼容性检查。
''' 只读取本地 Mod 文件内部的元数据（fabric.mod.json / mods.toml / mcmod.info），不联网。
''' </summary>
Public Class ModCompatIssue
    Public Property ModName As String = ""
    Public Property FileName As String = ""
    Public Property Reason As String = ""
    Public Property Detail As String = ""
    Public Property Suggestion As String = ""
End Class

Public Module ModPotatoModCompat

    Private Class ModMeta
        Public Property Name As String = ""
        Public Property Id As String = ""
        Public Property Loader As String = ""
        Public Property McRange As String = ""
        Public Property Dependencies As New List(Of String)
        Public Property FileName As String = ""
    End Class

    ''' <summary>
    ''' 判断版本范围是否包含目标版本。无法可靠判断时一律返回 True，避免误报打断启动。
    ''' </summary>
    Public Function VersionMatches(Range As String, VanillaName As String) As Boolean
        Try
            If String.IsNullOrWhiteSpace(Range) Then Return True
            Dim R As String = Range.Trim
            If R = "*" OrElse R.ToLower = "any" Then Return True
            If String.IsNullOrWhiteSpace(VanillaName) OrElse VanillaName = "Unknown" Then Return True
            Dim Target As Version = McVersion.NameToVersion(VanillaName)
            If Target.Major >= 1000 Then Return True

            'Maven 区间，例如 [1.20,1.21)、[1.20.1]、[1.18,)
            If R.StartsWith("[") OrElse R.StartsWith("(") Then
                Dim Inner As String = R.Trim("[]()".ToCharArray)
                Dim Parts() As String = Inner.Split(","c)
                Dim Low As Version = Nothing
                Dim High As Version = Nothing
                If Parts.Length > 0 AndAlso Parts(0).Trim.Length > 0 Then Low = McVersion.NameToVersion(Parts(0).Trim)
                If Parts.Length > 1 AndAlso Parts(1).Trim.Length > 0 Then High = McVersion.NameToVersion(Parts(1).Trim)
                If Low IsNot Nothing AndAlso Low.Major >= 1000 Then Low = Nothing
                If High IsNot Nothing AndAlso High.Major >= 1000 Then High = Nothing
                Dim LowOk As Boolean = Low Is Nothing OrElse Target.CompareTo(Low) >= 0
                Dim HighOk As Boolean = High Is Nothing OrElse
                    If(R.EndsWith(")"), Target.CompareTo(High) < 0, Target.CompareTo(High) <= 0)
                Return LowOk AndAlso HighOk
            End If

            'Fabric 多条件，例如 ">=1.20 <1.21"
            If R.Contains(" ") Then
                For Each Part In R.Split(" "c)
                    If Part.Trim.Length > 0 AndAlso Not VersionMatches(Part.Trim, VanillaName) Then Return False
                Next
                Return True
            End If

            '取出范围里的版本号文本
            Dim VerText As String = R
            For Each Prefix In {"~", "^", ">=", "<=", ">", "<", "="}
                If VerText.StartsWith(Prefix) Then
                    VerText = VerText.Substring(Prefix.Length)
                    Exit For
                End If
            Next
            Dim IsWildcard As Boolean = VerText.Contains("x") OrElse VerText.Contains("X") OrElse VerText.Contains("*")
            VerText = VerText.TrimEnd("x"c, "X"c, "*"c, "."c, " "c)
            If VerText.Length = 0 Then Return True
            Dim V As Version = McVersion.NameToVersion(VerText)
            If V.Major >= 1000 Then Return True

            '只比较到主版本 + 次版本，避免把 1.20.1 与 1.20.4 误判为不兼容
            If R.StartsWith(">=") Then Return Target.CompareTo(V) >= 0
            If R.StartsWith(">") Then Return Target.CompareTo(V) > 0
            If R.StartsWith("<=") Then Return Target.CompareTo(V) <= 0
            If R.StartsWith("<") Then Return Target.CompareTo(V) < 0
            If IsWildcard OrElse R.StartsWith("~") OrElse R.StartsWith("^") Then
                Return Target.Major = V.Major AndAlso Target.Minor = V.Minor
            End If
            Return Target.Major = V.Major AndAlso Target.Minor = V.Minor
        Catch ex As Exception
            Logger.Warn(ex, "pcl-potato：版本范围解析失败，按兼容处理")
            Return True
        End Try
    End Function

    Private Function IsBuiltinId(Id As String) As Boolean
        If String.IsNullOrWhiteSpace(Id) Then Return True
        Dim Lower As String = Id.ToLower
        Return {"minecraft", "java", "forge", "neoforge", "fabric", "fabricloader", "fabric-api",
                "fabricloader", "quilt_loader", "quilted_fabric_api", "liteloader"}.Contains(Lower)
    End Function

    Private Sub AddIssue(Issues As List(Of ModCompatIssue), M As ModMeta,
                         Reason As String, Detail As String, Suggestion As String)
        For Each Existing In Issues
            If Existing.FileName = M.FileName AndAlso Existing.Reason = Reason Then Return
        Next
        Issues.Add(New ModCompatIssue With {
            .ModName = M.Name,
            .FileName = M.FileName,
            .Reason = Reason,
            .Detail = Detail,
            .Suggestion = Suggestion})
    End Sub

    ''' <summary>
    ''' 检查指定实例 mods 文件夹中的 Mod 与即将启动的版本、加载器是否兼容。
    ''' </summary>
    Public Function CheckModCompatibility(Instance As McInstance) As List(Of ModCompatIssue)
        Dim Issues As New List(Of ModCompatIssue)
        Try
            If Instance Is Nothing Then Return Issues
            Dim Folder As String = Instance.PathIndie & "mods\"
            If Not Directory.Exists(Folder) Then Return Issues
            Dim V As McVersion = Instance.Version
            If V Is Nothing Then Return Issues
            Dim VanillaName As String = V.VanillaName
            Dim Loaders As ModLoaders = V.ModLoaders
            Dim HasFabric As Boolean = (Loaders And ModLoaders.Fabric) = ModLoaders.Fabric
            Dim HasForge As Boolean = (Loaders And (ModLoaders.Forge Or ModLoaders.NeoForge)) <> 0
            Dim HasAnyLoader As Boolean = Loaders <> ModLoaders.None

            Dim Metas As New List(Of ModMeta)
            For Each FilePath In Directory.EnumerateFiles(Folder)
                If Not FilePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim M As ModMeta = ReadModMeta(FilePath)
                If M IsNot Nothing Then Metas.Add(M)
            Next
            If Not Metas.Any Then Return Issues

            Dim InstalledIds As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each M In Metas
                If M.Id.Length > 0 Then InstalledIds.Add(M.Id)
            Next

            For Each M In Metas
                '1. 加载器不匹配
                If M.Loader = "fabric" AndAlso HasAnyLoader AndAlso Not HasFabric Then
                    AddIssue(Issues, M, "加载器不匹配",
                        "这是 Fabric 模组，但当前版本未安装 Fabric Loader。",
                        "换用该 Mod 的 Forge / NeoForge 版本，或为当前版本安装 Fabric Loader。")
                ElseIf (M.Loader = "forge" OrElse M.Loader = "neoforge") AndAlso HasAnyLoader AndAlso Not HasForge Then
                    AddIssue(Issues, M, "加载器不匹配",
                        "这是 Forge / NeoForge 模组，但当前版本未安装对应加载器。",
                        "换用该 Mod 的 Fabric 版本，或为当前版本安装 Forge / NeoForge。")
                End If

                '2. MC 版本不匹配
                If M.McRange.Length > 0 AndAlso Not VersionMatches(M.McRange, VanillaName) Then
                    AddIssue(Issues, M, "游戏版本不匹配",
                        "该 Mod 声明支持 " & M.McRange & "，与当前版本 " & VanillaName & " 不符。",
                        "下载与 " & VanillaName & " 对应的该 Mod 版本，或暂时移除它。")
                End If

                '3. 缺少必需依赖
                For Each Dep In M.Dependencies
                    If IsBuiltinId(Dep) Then Continue For
                    If InstalledIds.Contains(Dep) Then Continue For
                    AddIssue(Issues, M, "缺少前置依赖",
                        "该 Mod 需要前置 Mod「" & Dep & "」，但未在 mods 文件夹中找到。",
                        "安装 " & Dep & " 的对应版本，或暂时移除该 Mod。")
                Next
            Next
        Catch ex As Exception
            Logger.Warn(ex, "pcl-potato：模组兼容性检查失败，跳过本次检查")
        End Try
        Return Issues
    End Function

    Private Function ReadModMeta(FilePath As String) As ModMeta
        Try
            Using Zip As ZipArchive = ZipFile.OpenRead(FilePath)
                'Fabric / Quilt
                Dim E As ZipArchiveEntry = Zip.GetEntry("fabric.mod.json")
                If E Is Nothing Then E = Zip.GetEntry("quilt.mod.json")
                If E IsNot Nothing Then
                    Dim Text As String
                    Using Reader As New StreamReader(E.Open())
                        Text = Reader.ReadToEnd()
                    End Using
                    Dim J As JObject = JObject.Parse(Text)
                    Dim M As New ModMeta With {
                        .FileName = Path.GetFileName(FilePath),
                        .Loader = "fabric",
                        .Id = If(J("id")?.ToString, ""),
                        .Name = If(J("name")?.ToString, Path.GetFileNameWithoutExtension(FilePath))}
                    Dim Depends As JObject = TryCast(J("depends"), JObject)
                    If Depends IsNot Nothing Then
                        For Each Prop In Depends.Properties()
                            Dim Key As String = Prop.Name
                            Dim Value As String = Prop.Value.ToString
                            If Key.ToLower = "minecraft" Then
                                M.McRange = Value.Trim("[]""".ToCharArray)
                            ElseIf Not IsBuiltinId(Key) Then
                                M.Dependencies.Add(Key)
                            End If
                        Next
                    End If
                    Return M
                End If

                'Forge / NeoForge
                E = Zip.GetEntry("META-INF/mods.toml")
                If E Is Nothing Then E = Zip.GetEntry("META-INF/neoforge.mods.toml")
                If E IsNot Nothing Then
                    Dim Text As String
                    Using Reader As New StreamReader(E.Open())
                        Text = Reader.ReadToEnd()
                    End Using
                    Dim M As New ModMeta With {
                        .FileName = Path.GetFileName(FilePath),
                        .Loader = "forge",
                        .Name = Path.GetFileNameWithoutExtension(FilePath)}
                    Dim IdMatch As RegularExpressions.Match = RegularExpressions.Regex.Match(Text, "(?m)^\s*modId\s*=\s*""([^""]+)""")
                    If IdMatch.Success Then M.Id = IdMatch.Groups(1).Value
                    Dim NameMatch As RegularExpressions.Match = RegularExpressions.Regex.Match(Text, "(?m)^\s*displayName\s*=\s*""([^""]+)""")
                    If NameMatch.Success Then M.Name = NameMatch.Groups(1).Value
                    '每个 [[dependencies.xxx]] 块
                    For Each Block As RegularExpressions.Match In RegularExpressions.Regex.Matches(Text, "(?s)\[\[dependencies\.[^\]]+\]\](?=(?:\r?\n\[\[)|$)")
                        Dim B As String = Block.Value
                        Dim DepId As RegularExpressions.Match = RegularExpressions.Regex.Match(B, "(?m)^\s*modId\s*=\s*""([^""]+)""")
                        If Not DepId.Success Then Continue For
                        Dim Key As String = DepId.Groups(1).Value
                        Dim Mandatory As RegularExpressions.Match = RegularExpressions.Regex.Match(B, "(?m)^\s*mandatory\s*=\s*(true|false)")
                        If Mandatory.Success AndAlso Mandatory.Groups(1).Value.ToLower = "false" Then Continue For
                        Dim RangeMatch As RegularExpressions.Match = RegularExpressions.Regex.Match(B, "(?m)^\s*versionRange\s*=\s*""([^""]+)""")
                        If Key.ToLower = "minecraft" Then
                            If RangeMatch.Success Then M.McRange = RangeMatch.Groups(1).Value
                        ElseIf Not IsBuiltinId(Key) Then
                            M.Dependencies.Add(Key)
                        End If
                    Next
                    Return M
                End If

                '老 Forge（1.7 ~ 1.12）
                E = Zip.GetEntry("mcmod.info")
                If E IsNot Nothing Then
                    Dim Text As String
                    Using Reader As New StreamReader(E.Open())
                        Text = Reader.ReadToEnd()
                    End Using
                    Dim M As New ModMeta With {
                        .FileName = Path.GetFileName(FilePath),
                        .Loader = "forge",
                        .Name = Path.GetFileNameWithoutExtension(FilePath)}
                    Dim Arr As JArray = TryCast(JToken.Parse(Text), JArray)
                    If Arr IsNot Nothing AndAlso Arr.Count > 0 Then
                        Dim First As JObject = TryCast(Arr(0), JObject)
                        If First IsNot Nothing Then
                            If First("modid") IsNot Nothing Then M.Id = First("modid").ToString
                            If First("name") IsNot Nothing Then M.Name = First("name").ToString
                            If First("mcversion") IsNot Nothing Then M.McRange = First("mcversion").ToString
                        End If
                    End If
                    Return M
                End If
            End Using
        Catch ex As Exception
            Logger.Warn(ex, "pcl-potato：读取 Mod 元数据失败 " & Path.GetFileName(FilePath))
        End Try
        Return Nothing
    End Function

    ''' <summary>
    ''' 生成弹窗正文。
    ''' </summary>
    Public Function BuildWarningText(Issues As List(Of ModCompatIssue), Instance As McInstance) As String
        Dim Text As String = "启动前检查发现以下 Mod 可能与当前版本不兼容：" & vbCrLf
        Dim VanillaName As String = If(Instance?.Version?.VanillaName, "未知版本")
        Text &= "即将启动：" & VanillaName
        If Instance IsNot Nothing AndAlso Instance.Version IsNot Nothing Then
            Text &= "（加载器：" & Instance.Version.ModLoaders.ToString & "）"
        End If
        Text &= vbCrLf & vbCrLf
        Dim Count As Integer = 0
        For Each Issue In Issues
            Count += 1
            If Count > 8 Then
                Text &= "…… 另有 " & (Issues.Count - 8) & " 项，可在「前往模组管理」中查看。" & vbCrLf
                Exit For
            End If
            Text &= Count & ". " & Issue.ModName & "（" & Issue.Reason & "）" & vbCrLf
            Text &= "   " & Issue.Detail & vbCrLf
            Text &= "   建议：" & Issue.Suggestion & vbCrLf
        Next
        Text &= vbCrLf & "你可以继续启动（可能崩溃），或取消启动并前往模组管理处理。"
        Return Text
    End Function

End Module
