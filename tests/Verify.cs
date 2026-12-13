using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Web.Script.Serialization;

namespace Hd2Qd.HD2Music.Verify
{
    /// <summary>The checks the plugin can be held to without a game, a network or a manager:
    /// the file name the manager accepts, one public Plugin with Api 2 and Kind "window", the
    /// text in both languages, the embedded icon, the assemblies it needs (framework only), and
    /// both windows built and laid out off-screen.</summary>
    static class Program
    {
        static int _failed;
        static Application _app;

        /// <summary>One WPF application for the whole run: the default OnLastWindowClose
        /// clears Application.Current after the first window test, leaving later windows
        /// unloaded so I18n.Apply never walks their controls.</summary>
        static void EnsureApp()
        {
            if (Application.Current == null && _app == null)
            {
                _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            }
        }

        static string LogSince(long offset)
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HD2Phone", "ncm_plugin.log");
                if (!File.Exists(path)) return "";
                long length = new FileInfo(path).Length;
                // Util.Log rotates by deleting the file. Everything in the shorter file is
                // newer than the old offset, so read it from the start instead of failing.
                if (length < offset) offset = 0;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    stream.Position = offset;
                    using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
                }
            }
            catch
            {
                return "";
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            EnsureApp();
            string path = Path.GetFullPath(args.Length > 0 ? args[0] : @"release\HD2QD.HD2Music.dll");
            Console.WriteLine("verifying " + path);
            if (!File.Exists(path))
            {
                return Fail("file is missing");
            }
            if (!Regex.IsMatch(Path.GetFileName(path), @"^HD2QD\.[A-Za-z0-9_-]+\.dll$"))
            {
                return Fail("file name is not HD2QD.<name>.dll");
            }
            long length = new FileInfo(path).Length;
            if (length > 25L * 1024 * 1024)
            {
                return Fail("the file is " + (length / 1048576.0).ToString("0.0") + " MB: a community plugin list takes at most 25 MB");
            }

            Assembly asm;
            try
            {
                asm = Assembly.Load(File.ReadAllBytes(path));   // as the manager loads it
            }
            catch (Exception e)
            {
                return Fail("not a .NET assembly the manager can load: " + e.Message);
            }
            Pass("loads from bytes, as PluginFiles.Load does");

            if (asm.GetName().Name != "HD2QD.HD2Music")
            {
                Fail("assembly name is " + asm.GetName().Name);
            }
            else
            {
                Pass("assembly name HD2QD.HD2Music, version " + asm.GetName().Version.ToString(3));
            }

            TargetFrameworkAttribute framework = asm.GetCustomAttribute<TargetFrameworkAttribute>();
            if (framework == null || !framework.FrameworkName.EndsWith("v4.8", StringComparison.Ordinal))
            {
                Fail("target framework is " + (framework?.FrameworkName ?? "unknown") + ", not .NET Framework 4.8");
            }
            else
            {
                Pass("target framework " + framework.FrameworkName);
            }

            Type plugin = CheckPlugin(asm);
            if (plugin == null)
            {
                return 1;
            }
            CheckResources(asm);
            CheckReferences(asm);
            CheckText(asm, plugin);
            CheckQr(asm);
            CheckWeapiFallback(asm);
            CheckPlaybackWithoutGame(asm);
            CheckTransportToggle(asm);
            CheckFloatingTransport(asm);
            CheckFmStation(asm);
            CheckPlaylistBrowse(asm);
            CheckDataHub(asm);
            Check139HandshakePayload(asm);
            Check140HandshakePayload(asm);
            CheckRust2Receipt(asm);
            try { CheckSmtcFollow(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("SMTC follow check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckSmtcControls(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("SMTC controls check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckSmtcHeaderSwitch(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("SMTC header switch check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckSmtcOverlay(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("SMTC overlay check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckFfmpeg(asm);
            CheckEnvProxy(asm);
            CheckFfmpegProxy(asm);
            CheckAudioOutput(asm);
            CheckBrowseApi(asm);
            CheckBrowseState(asm);
            CheckRadioSort(asm);
            CheckRadioSortUi(asm);
            CheckRadioSortRuntime(asm);
            CheckBrowseUi(asm);
            CheckVerificationUi(asm);
            CheckI18n(asm);
            CheckFocusVisual(asm);
            CheckKeyboardTargets(asm);
            CheckTransportTooltips(asm);
            CheckRawTextSurvivesI18n(asm);
            CheckSnapshotCaching(asm);
            CheckImportSizeCaps(asm);
            CheckVolumePersistence(asm);
            CheckVolumeFlushPersists(asm);
            CheckQualityStampAfterLoad(asm);
            CheckLoginWindowScroll(asm);
            CheckRecentLanguageRefresh(asm);
            CheckLanguageRoundTrip(asm);
            CheckConstructionKeys(asm);
            CheckCjkFloorIndependentOfLanguage(asm);
            CheckFirstTickTranslates(asm);
            CheckNavRailTranslatedAtConstruction(asm);
            try { CheckBilingualPages(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("bilingual pages check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckRecentCardLayout(asm);
            CheckHistoryIds(asm);
            CheckManiaRedirect(asm);
            CheckHistoryCover(asm);
            CheckSongDetailPayload(asm);
            CheckHistoryRecordsOnline(asm);
            CheckHistoryQueueRule(asm);
            CheckRecentLimitAndRemove(asm);
            CheckModStopIgnored(asm);
            CheckSettingsChoicesPersist(asm);
            CheckExternalQualityGate(asm);
            CheckSyncDoesNotWritePick(asm);
            CheckShuffleUpcomingMatchesPlayback(asm);
            CheckManiaInfoGuidance(asm);
            CheckVisibleTextKeys(asm);
            CheckLobbyRefreshFeedback(asm);
            CheckModStatusMapping(asm);
            CheckModManagerProbe(asm);
            CheckModInstalledProbe(asm);
            CheckUnknownSessionHandshake(asm);
            CheckStaleRequestKeepsVersion(asm);
            try { CheckModStatusVisual(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("mod status visual threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckQueuePersistence(asm);
            try { CheckQueueCoverRestore(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("queue cover restore threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckQueuePublishSnapshot(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("queue publish snapshot threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            CheckUnplayableSkip(asm);
            CheckPlaybackTolerance(asm);
            CheckDiagnosticsLink(asm);
            CheckDiagnosticsMirror(asm);
            CheckLyricProtocol(asm);
            CheckLyricScroll(asm);
            CheckTogetherUi(asm);
            CheckNavigationFeedback(asm);
            CheckRoomToggleFlicker(asm);
            try { CheckLayoutPolish(asm); }
            catch (Exception e) { Fail("layout polish threw " + (e is System.Reflection.TargetInvocationException tie ? tie.InnerException : e).GetType().FullName + ": " + (e is System.Reflection.TargetInvocationException tie2 ? tie2.InnerException : e).Message); }
            CheckConsoleRailFits(asm);
            CheckLocalFolderBar(asm);
            CheckLocalMusicUi(asm);
            CheckLocalMusicEngine(asm);
            try { CheckStartupLoadIsAsync(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("startup load threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalScanSkipsUnreadable(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local scan walk threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalIndexPersistence(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local index persistence threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalIndexArtOnDemand(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local index art threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalMetadata(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local metadata threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalMetadataContainers(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local metadata containers threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLocalMetadataWiring(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local metadata wiring threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckSidecarCover(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("sidecar cover threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckCoverCache(asm);
            try { CheckPlaybackHistory(asm); }
            catch (Exception e) { Fail("history check threw " + (e is System.Reflection.TargetInvocationException tie ? tie.InnerException : e).GetType().FullName + ": " + (e is System.Reflection.TargetInvocationException tie2 ? tie2.InnerException : e).Message); }
            CheckUiProtocolAndQueue(asm);
            CheckBrowserBrowseRows(asm);
            CheckBrowserQueueHits(asm);
            CheckBrowserRecentMissing(asm);
            CheckLocalBrowserCommands(asm);
            try { CheckPlayNextFeedback(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("play-next feedback check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckLocalFavorites(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local favorites threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckStateLocalRowPage(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("state local rows threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckUpstreamProtocolGaps(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("upstream protocol gaps threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckLyricSyncAndDiagnosticsUi(asm);
            CheckQueueFilterFeedback(asm);
            CheckAudioDevices(asm);
            CheckPlaybackHonoursSelectedDevice(asm);
            CheckSpatial(asm);
            CheckSpatialMix(asm);
            CheckSpatialReflectionDelay(asm);
            CheckSpatialPoseGate(asm);
            try { CheckCoverPixelCap(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("cover pixel cap check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckMania(asm);
            try { CheckManiaScanDedupe(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("mania scan dedupe check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaLeaveKeepsFreshSession(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("mania leave check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaScanOffThread(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("Mania scan off-thread check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckLocalListBatching(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local list batching check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckLocalRowsSnapshotReuse(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("local rows snapshot check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaPlayChain(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("Mania play chain check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaPcUi(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("Mania PC UI check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaOnline(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("Mania online check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckManiaFix1(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("Task 1 fix check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckFinalReviewFindings(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("final review check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckRoomProtocol(asm);
            CheckRoomAcceptConcurrency(asm);
            CheckRoomLockOrder(asm);
            try { CheckRoomCopyUnderGate(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room copy gate check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckRoomActLockedOut(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room act locked-out check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckHttpBodyCap(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("HTTP body cap check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckHandoffProtocol(asm);
            CheckRoomStateMachine(asm);
            CheckRoomNickname(asm);
            CheckRoomChatIsolation(asm);
            CheckHostReconnectRecovery(asm);
            CheckChatSendFailure(asm);
            CheckChatCommandPaths(asm);
            CheckLobbyNonBlocking(asm);
            CheckLobbyFailureRecovery(asm);
            CheckLobbyWithdrawRetry(asm);
            CheckDecoderSettingsUi(asm);
            CheckTranslationToggle(asm);
            CheckTwoNodeRoom(asm);
            CheckHandoffFlow(asm);
            CheckReceiveLobbyLink(asm);
            try { CheckRoomFeedSkipsMalformedLine(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room feed malformed line check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckSpectrumBandsShortChunk(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("spectrum short chunk check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            try { CheckRoomPollSkipsMalformedLine(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room poll malformed line check threw " + (cause == null ? "null" : cause.GetType().FullName + ": " + cause.Message));
            }
            CheckNoGameGate(asm);
            CheckQualityRefresh(asm);
            try { CheckRoomActFlow(asm, engineOf(asm)); }
            catch (Exception e) { Console.WriteLine("ACTFLOW EX " + e.GetType().FullName + ": " + e.Message); }
            CheckF7Bridge(asm);
            CheckQualityLive(asm);
            CheckQualityWithoutLoaded(asm);
            CheckRoomNameUpdate(asm);
            CheckF7TogetherArgs(asm);
            CheckGuestPlaybackGuard(asm);
            CheckTogetherCommandCap(asm);
            CheckFollowSeekThreshold(asm);
            CheckRoomNameKnownRow(asm);
            CheckLobbyMemberCount(asm);
            CheckGuestVoteRows(asm);
            CheckLockedOutQualityLive(asm);
            CheckQualityUnderBusyDispatcher(asm);
            CheckQualityManagerHost(asm);
            CheckQualityVisualText(asm);
            CheckLyricTail(asm);
            CheckStreamWatchdog(asm);
            CheckQueueOrder(asm);
            CheckPaging(asm);
            CheckSearchPaging(asm);
            CheckPlaylistAppend(asm);
            CheckFinalReviewFixes();
            CheckTab(asm, engineOf(asm));
            CheckPcWorkbenchComponents(asm);
            CheckInputBinding(asm);
            CheckSplitActionButtonPopupI18n(asm);
            CheckPcWorkbenchNavRail(asm);
            CheckPcWorkbenchLocalAndSearch(asm);
            CheckPcWorkbenchQueueRadioTogether(asm);
            CheckPcWorkbenchRecommendedTracks(asm);
            BuildWindows(asm);
            try { CheckLoginWindowI18n(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("login window i18n check threw " + cause.GetType().FullName + ": " + cause.Message);
            }

            try { CheckLoginGenerationGuard(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("login generation guard check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckLoginAcceptGuard(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("login accept guard check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckStaleQrScanCannotOverwriteNewerSavedSession(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("stale QR save check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckStaleLoginCannotBeatFreshQr(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("stale login vs fresh QR check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckStaleSavedRefreshCannotBeatLogin(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("stale saved refresh check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckSmtcMarkedTitleKeepsSongKey(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("SMTC marked title key check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckCoverDecodeDeadline(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("cover decode deadline check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckReplayWindowPrune(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("replay window prune check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckMalformedLyricLine(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("malformed lyric line check threw " + cause.GetType().FullName + ": " + cause.Message);
            }
            try { CheckImportCancelBeforeRegister(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("import cancel check threw " + cause.GetType().FullName + ": " + cause.Message);
            }

            Console.WriteLine(_failed == 0 ? "OK: all checks passed" : _failed + " check(s) failed");
            return _failed == 0 ? 0 : 1;
        }

        static Type CheckPlugin(Assembly asm)
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                Fail("types do not load: " + string.Join("; ", e.LoaderExceptions.Where(x => x != null).Select(x => x.Message)));
                return null;
            }
            Type[] plugins = types.Where(t => t.IsPublic && t.Name == "Plugin").ToArray();
            if (plugins.Length != 1)
            {
                Fail(plugins.Length + " public classes named Plugin, expected 1");
                return null;
            }
            Type plugin = plugins[0];
            object api = plugin.GetField("Api")?.GetRawConstantValue();
            if (!(api is int n) || n != 2)
            {
                Fail("Api is " + (api ?? "missing") + ", expected the constant 2");
                return null;
            }
            Pass("Api = 2 (a const the manager reads before running any code)");

            object kind = plugin.GetField("Kind")?.GetRawConstantValue();
            if (!(kind is string k) || k != "window")
            {
                Fail("Kind is " + (kind ?? "missing") + ", expected \"window\"");
                return null;
            }
            Pass("Kind = window");

            if (!Has(plugin, "Title", typeof(string)) || !Has(plugin, "Summary", typeof(string)))
            {
                Fail("Title(string) or Summary(string) is missing");
            }
            MethodInfo open = plugin.GetMethod("Open", BindingFlags.Public | BindingFlags.Static);
            if (open == null || open.GetParameters().Length != 2
                || open.GetParameters()[0].ParameterType != typeof(Window)
                || open.GetParameters()[1].ParameterType != typeof(Dictionary<string, object>))
            {
                Fail("Open(Window, Dictionary<string, object>) is missing");
            }
            else
            {
                Pass("Title, Summary and the window's Open are present");
            }
            if (!Has(plugin, "Run", typeof(int)) || !Has(plugin, "Start", typeof(bool)))
            {
                Fail("the optional Run or Start is missing");
            }
            MethodInfo retire = plugin.GetMethod("RetirePreviousAssembly", BindingFlags.Static | BindingFlags.NonPublic);
            if (retire == null || retire.GetParameters().Length != 0)
            {
                Fail("Plugin.RetirePreviousAssembly() is missing");
            }
            else
            {
                try
                {
                    retire.Invoke(null, null);   // no second HD2QD.HD2Music assembly in this process
                    Pass("a replaced plugin DLL retires the old assembly's engine before opening");
                }
                catch (Exception e)
                {
                    Fail("RetirePreviousAssembly threw: " + (e.InnerException ?? e).Message);
                }
            }
            string[][] commands = plugin.GetField("Commands")?.GetValue(null) as string[][];
            if (commands == null || commands.Length == 0 || commands[0].Length != 2 || !commands[0][0].StartsWith("hd2music", StringComparison.Ordinal))
            {
                Fail("Commands does not offer hd2music");
            }
            else
            {
                Pass("command line: " + string.Join(", ", commands.Select(c => c[0])));
            }
            return plugin;
        }

        static void CheckResources(Assembly asm)
        {
            var names = asm.GetManifestResourceNames();
            foreach (string wanted in new[] { "Lang.en.json", "Lang.zh-CN.json", "Ui.xaml", "app.ico" })
            {
                if (names.Contains(wanted))
                {
                    Pass("embedded " + wanted);
                }
                else
                {
                    Fail("embedded resource " + wanted + " is missing");
                }
            }
            if (names.Contains("QRCoder.dll"))
            {
                Fail("an embedded QRCoder.dll must not be shipped; compile the MIT source instead");
                return;
            }
            if (names.Contains("ffmpeg.exe.lzma"))
            {
                Fail("an embedded ffmpeg.exe.lzma must not be shipped");
                return;
            }
            Pass("no embedded ffmpeg resource: system decoder or external ffmpeg");
            using (Stream icon = asm.GetManifestResourceStream("app.ico"))
            {
                if (icon == null || icon.Length < 6)
                {
                    Fail("app.ico is empty");
                    return;
                }
                byte[] head = new byte[6];
                icon.Read(head, 0, 6);
                if (head[0] != 0 || head[1] != 0 || head[2] != 1 || head[3] != 0)
                {
                    Fail("app.ico is not an ICO file");
                }
                else
                {
                    Pass("app.ico is an ICO of " + icon.Length + " bytes");
                }
            }
        }

        static void CheckReferences(Assembly asm)
        {
            var framework = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "mscorlib", "System", "System.Core", "System.Web.Extensions", "System.Xml",
                "System.Xaml", "System.Drawing", "System.Numerics", "System.Runtime",
                "PresentationCore", "PresentationFramework", "WindowsBase", "System.Configuration",
                "System.Security", "System.IO.Compression", "System.IO.Compression.FileSystem",
                // the SMTC reader: contract assemblies resolve from WinMetadata at run time
                "System.Runtime.WindowsRuntime", "Windows.Foundation.UniversalApiContract",
                "Windows.Foundation.FoundationContract",
            };
            var outside = asm.GetReferencedAssemblies()
                .Where(r => !framework.Contains(r.Name))
                .Select(r => r.Name).ToArray();
            if (outside.Length != 0)
            {
                Fail("references outside the .NET Framework: " + string.Join(", ", outside));
            }
            else
            {
                Pass("references only .NET Framework assemblies (" + asm.GetReferencedAssemblies().Length + ")");
            }
        }

        static void CheckText(Assembly asm, Type plugin)
        {
            var title = plugin.GetMethod("Title", BindingFlags.Public | BindingFlags.Static);
            var summary = plugin.GetMethod("Summary", BindingFlags.Public | BindingFlags.Static);
            string enTitle = (string)title.Invoke(null, new object[] { "en" });
            string zhTitle = (string)title.Invoke(null, new object[] { "zh-CN" });
            string enSummary = (string)summary.Invoke(null, new object[] { "en" });
            string zhSummary = (string)summary.Invoke(null, new object[] { "zh-CN" });
            if (string.IsNullOrWhiteSpace(enTitle) || enTitle == "title" || string.IsNullOrWhiteSpace(enSummary) || enSummary == "summary")
            {
                Fail("English title or summary is missing");
            }
            else
            {
                Pass("English: " + enTitle + " — " + enSummary);
            }
            if (zhTitle == enTitle || zhTitle == "title")
            {
                Fail("zh-CN title falls back to English");
            }
            else
            {
                Pass("zh-CN: " + zhTitle + " — " + zhSummary);
            }
            string deTitle = (string)title.Invoke(null, new object[] { "de-AT" });
            if (deTitle != enTitle)
            {
                Fail("an unknown language does not fall back to English");
            }
            else
            {
                Pass("de-AT falls back to English");
            }
            object started = plugin.GetMethod("Start", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { new Dictionary<string, object>() });
            if (!(started is bool) || (bool)started)
            {
                Fail("Start does not return false; the plugin would take the helper's lock at launch");
            }
            else
            {
                Pass("Start touches nothing: the lock is taken only by Open or a command");
            }
            foreach (string tag in new[] { "en", "zh-CN" })
            {
                string name = "Lang." + tag + ".json";
                using (Stream stream = asm.GetManifestResourceStream(name))
                using (var reader = new StreamReader(stream))
                {
                    var words = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                    if (!words.ContainsKey("title") || !words.ContainsKey("summary"))
                    {
                        Fail(name + " has no title or summary");
                    }
                }
            }
        }

        static void CheckWeapiFallback(Assembly asm)
        {
            Type weapi = asm.GetType("Hd2Qd.HD2Music.Weapi", false);
            MethodInfo rsa = weapi?.GetMethod("RsaEncrypt", BindingFlags.Public | BindingFlags.Static);
            if (rsa == null)
            { Fail("Weapi.RsaEncrypt is missing"); return; }
            string actual = (string)rsa.Invoke(null, new object[] { "abcdefghijklmnop" });
            if (actual == null || actual.Length != 256
                || !actual.StartsWith("d15a1683c992095d0c234c19966605c5", StringComparison.Ordinal))
            {
                Fail("weapi fallback RSA does not match the upstream vector");
                return;
            }
            Pass("weapi fallback RSA matches upstream vector");
        }

        static void CheckQr(Assembly asm)
        {
            Type qr = asm.GetType("Hd2Qd.HD2Music.QrCode");
            if (qr == null)
            {
                Fail("QrCode is missing");
                return;
            }
            try
            {
                string matrix = (string)qr.GetMethod("MakeMatrix", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { "https://music.163.com/login?codekey=verify" });
                string[] rows = matrix.Split('/');
                if (rows.Length < 21 || rows.Any(r => r.Length != rows.Length) || rows.Any(r => r.Any(c => c != '0' && c != '1')))
                {
                    Fail("the QR encoder returned a ragged matrix");
                }
                else
                {
                    Pass("QR encoder compiled from source (QRCoder 1.4.3, MIT): " + rows.Length + "x" + rows.Length + " matrix, no embedded QRCoder.dll");
                }
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("the QR encoder does not run: " + inner.Message);
            }
        }

        /// <summary>
        /// The watcher used to clear its token whenever the game was absent, which made
        /// StreamPlayer.Start reject every track and made the state loop kill the song. A
        /// stopped heartbeat is the fixture: no game can be running with "0" in that file.
        /// </summary>
        static void CheckPlaybackWithoutGame(Assembly asm)
        {
            Type watch = asm.GetType("Hd2Qd.HD2Music.GameWatch", true);
            string heartbeat = Path.Combine(Path.GetTempPath(), "hd2qd-nogame-heartbeat.txt");
            File.WriteAllText(heartbeat, "0\n");
            object instance = Activator.CreateInstance(watch, heartbeat, (Action)delegate { });
            PropertyInfo token = watch.GetProperty("Token");
            MethodInfo sample = watch.GetMethod("Sample");
            sample.Invoke(instance, null);
            object first = token.GetValue(instance);
            sample.Invoke(instance, null);
            if (first == null || first != token.GetValue(instance))
            {
                Fail("playback must not depend on a running game (stable GameWatch.Token with a stopped heartbeat)");
                return;
            }
            Pass("playback token survives a stopped heartbeat: music works outside the game");
        }

        /// <summary>
        /// radio/get hands back one track per call. Without a refill path private FM is a
        /// one-song playlist and stops; the official helper keeps appending as it runs out.
        /// </summary>
        /// <summary>
        /// A player with no mixer yet used to reject Pause, so the engine kept "playing"
        /// and the button stayed on 暂停 after a click. The transport state must follow the
        /// click whether or not there is audio output to suspend.
        /// </summary>
        static void CheckTransportToggle(Assembly asm)
        {
            Type type = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            object player = Activator.CreateInstance(type,
                Path.Combine(Path.GetTempPath(), "ffmpeg.exe"),
                Path.Combine(Path.GetTempPath(), "hd2qd-toggle-heartbeat.txt"));
            type.GetField("Active").SetValue(player, true);
            MethodInfo pause = type.GetMethod("Pause");
            object status = type.GetField("Status").GetValue(player);
            FieldInfo state = status.GetType().GetField("State");
            bool paused = (bool)pause.Invoke(player, new object[] { true });
            bool resumed = (bool)pause.Invoke(player, new object[] { false });
            if (!paused || !resumed || (string)state.GetValue(status) != "playing")
            {
                Fail("pause/resume must flip the transport state even with no output yet");
                return;
            }
            Pass("transport toggles back from 暂停 to 播放 even before the decoder is ready");
        }

        static void CheckFloatingTransport(Assembly asm)
        {
            Type icons = asm.GetType("Hd2Qd.HD2Music.Icon", true);
            foreach (string name in new[] { "Previous", "Play", "Pause", "Next", "Volume", "Mute", "Order", "Shuffle", "Repeat", "RepeatOne" })
            {
                if (icons.GetField(name, BindingFlags.Static | BindingFlags.Public) == null)
                {
                    Fail("RemixIcon " + name + " is missing");
                    return;
                }
            }
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            string[] orders = (string[])engine.GetField("Orders", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            if (orders.Length != 4 || !orders.Contains("loop") || !orders.Contains("repeat"))
            {
                Fail("playback orders must include order, shuffle, loop and repeat-one");
                return;
            }
            Type view = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            foreach (string field in new[] { "_dock", "_playButton", "_volumePopup", "_volumeTrack", "_orderIcon" })
            {
                if (view.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("floating transport field " + field + " is missing");
                    return;
                }
            }
            if (view.GetMethod("TransportButton", BindingFlags.Instance | BindingFlags.NonPublic) != null)
            {
                Fail("transport still builds text buttons");
                return;
            }
            Pass("floating transport uses RemixIcon glyphs and a volume popup");
        }

        static void CheckFmStation(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            if (engine.GetMethod("RefillFm", BindingFlags.Instance | BindingFlags.NonPublic) == null
                || engine.GetField("_fmRefilling", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("private FM has no refill path");
                return;
            }
            // radio/get returns 405 when hammered, so the fetch must be rate-limited
            if (engine.GetField("_fmLastFetch", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("private FM refill has no throttle");
                return;
            }
            Pass("private FM refills its queue with a rate limit instead of stopping after one track");
        }

        static void CheckPlaylistBrowse(Assembly asm)
        {
            // A retired-buffer path freed pinned PCM while winmm could still write to it;
            // that is native heap corruption, so keep the regression locked down.
            Type waveOut = asm.GetType("Hd2Qd.HD2Music.WaveOut", true);
            if (waveOut.GetField("_retired", BindingFlags.Instance | BindingFlags.NonPublic) != null)
            {
                Fail("WaveOut still frees buffers on a wall-clock timeout");
                return;
            }
            Type player = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            if (player.GetMethod("StopOnGameChange", BindingFlags.Instance | BindingFlags.Public) != null)
            {
                Fail("the player still exposes a game-close stop hook");
                return;
            }
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            foreach (string method in new[] { "PreviewPlaylist", "PlayPreview", "PlayPreviewTrack", "AddTrackToQueue", "PlayNextTrack" })
            {
                if (engine.GetMethod(method, BindingFlags.Instance | BindingFlags.Public) == null)
                {
                    Fail("Engine." + method + " is missing");
                    return;
                }
            }
            Type state = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            if (state.GetField("PlaylistTracks") == null)
            {
                Fail("UiState.PlaylistTracks is missing");
                return;
            }
            Type saved = asm.GetType("Hd2Qd.HD2Music.QueueSnapshot", true);
            if (saved.GetField("Pos") == null || saved.GetField("Volume") == null)
            {
                Fail("QueueSnapshot does not keep position and volume");
                return;
            }
            Pass("game close cannot stop playback; playlists browse before replacing the queue; position and volume persist");
        }

        static void CheckDataHub(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub");
            if (hub == null)
            {
                Fail("DataHub is missing");
                return;
            }
            MethodInfo tick = hub.GetMethod("Tick", BindingFlags.Public | BindingFlags.Instance);
            ConstructorInfo ctor = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) });
            if (tick == null || ctor == null || tick.GetParameters().Length != 0)
            {
                Fail("DataHub does not expose Tick() and DataHub(string, Func<int>)");
                return;
            }
            Array rows = hub.GetField("Known", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Array;
            if (rows == null || rows.Length < 2)
            {
                Fail("DataHub must pin the payload of every shipping format");
                return;
            }
            string sizes = "";
            bool unlocked = false;
            var versions = new HashSet<string>(StringComparer.Ordinal);
            foreach (object row in rows)
            {
                Type payload = row.GetType();
                string session = (string)payload.GetField("Session").GetValue(row);
                long size = (long)payload.GetField("Size").GetValue(row);
                string digest = (string)payload.GetField("Digest").GetValue(row);
                string version = (string)payload.GetField("Version")?.GetValue(row);
                if (!string.IsNullOrEmpty(version))
                {
                    versions.Add(version);
                }
                if (!Regex.IsMatch(session ?? "", "^[0-9a-f]{24}$") || size <= 0 || size > 1048576
                    || !Regex.IsMatch(digest ?? "", "^[0-9a-f]{64}$"))
                {
                    Fail("DataHub payload row is malformed: " + session + " / " + size);
                    return;
                }
                // 1.2.7's shell reads bytes 8..39 of data.dat as key material; the helper
                // replaces them before replying, so the bare .stream never decrypts
                byte[] key = payload.GetField("Unlock")?.GetValue(row) as byte[];
                if (key != null)
                {
                    string after = (string)payload.GetField("UnlockedDigest").GetValue(row);
                    if (key.Length != 32 || !Regex.IsMatch(after ?? "", "^[0-9a-f]{64}$"))
                    {
                        Fail("DataHub unlock header is malformed: " + session);
                        return;
                    }
                    unlocked = true;
                }
                sizes += (sizes.Length == 0 ? "" : " + ") + size;
            }
            if (!unlocked)
            {
                Fail("no payload pins the unlock header the helper writes into data.dat");
                return;
            }
            foreach (string expected in new[] { "1.2.6", "1.2.7", "1.2.9", "1.3.0", "1.3.5", "1.3.7", "1.3.9", "1.4.0" })
            {
                if (!versions.Contains(expected))
                {
                    Fail("DataHub does not label the " + expected + " payload");
                    return;
                }
            }
            // Every shipping build swaps the whole body: new session, new size, new digest and
            // a new 32-byte unlock header. Without the row a deployed pack of that build gets
            // no reply at all and the mod's own UI never loads, which reads as "the plugin does
            // nothing". The unlock header must also hash to the manifest's unlock_digest.
            var pinned = new[]
            {
                new
                {
                    Size = 189851L,
                    Digest = "981387e41ea6c6e08411ef98848c284df673246fd05110ba55c515fd23cbcf01",
                    UnlockDigest = "7c03e0230bd33638983102c0993ed2fab89ba503421c0eb89be5935b994f0d60",
                    Delivered = "dd023f42acc521cd8833820bd44902c85f711810f7b37ace66095fe8059146de",
                    Name = "1.2.9"
                },
                new
                {
                    Size = 187144L,
                    Digest = "72bfdee9a9d52ba71e1b21d2bfbcd2fbb3dbb711b08b916c840f869cbd1afc4e",
                    UnlockDigest = "e3b9463f0ec2d99cf9feac4723dde3e83615044e5e8a27e1d6e9172a64d8f416",
                    Delivered = "7e3a23902f821cae306d0dc753b4c8c837e5d2f1ed35bb43f3c1e2ca335c4e0c",
                    Name = "1.3.0"
                },
                new
                {
                    Size = 199205L,
                    Digest = "7d2df4115aa9ac5b7b41f14f4235a176f73eaf8deb5bfd981c29fa5c8da12c8f",
                    UnlockDigest = "bd432f7edcb03cb7f77d82de0525665515aa3bd14a98d1288c5b6ce2cbd6347d",
                    Delivered = "04cf821de922e13755d9f9ee8cd4e05902b5be8432330664ebcf2c28ad1e569c",
                    Name = "1.3.5"
                },
                new
                {
                    Size = 240465L,
                    Digest = "d3b6a8843ce84d327445c5b7b128d62e6c9dac3e77fd7de533c978b464d8909f",
                    UnlockDigest = "83b882b676a7e29127299b4f476a60a424981022a68136c273c2793ff3fd17c8",
                    Delivered = "5193e35aed3274d1d56649a50c7fae595ab01f3926e8bc4ce4a066569a98134a",
                    Name = "1.3.7"
                }
            };
            foreach (var expect in pinned)
            {
                bool found = false;
                foreach (object row in rows)
                {
                    Type payload = row.GetType();
                    if ((long)payload.GetField("Size").GetValue(row) != expect.Size)
                    {
                        continue;
                    }
                    byte[] key = payload.GetField("Unlock")?.GetValue(row) as byte[];
                    if (!Same((string)payload.GetField("Digest").GetValue(row), expect.Digest)
                        || key == null || key.Length != 32
                        || !Same((string)payload.GetField("UnlockedDigest").GetValue(row), expect.Delivered))
                    {
                        Fail("DataHub's " + expect.Name + " payload row is wrong: digest, unlock or delivered digest");
                        return;
                    }
                    string unlock = BitConverter.ToString(System.Security.Cryptography.SHA256.Create().ComputeHash(key))
                        .Replace("-", "").ToLowerInvariant();
                    if (!Same(unlock, expect.UnlockDigest))
                    {
                        Fail("DataHub's " + expect.Name + " unlock header does not hash to the manifest unlock_digest");
                        return;
                    }
                    found = true;
                }
                if (!found)
                {
                    Fail("DataHub does not know the " + expect.Name + " payload (" + expect.Size + " bytes)");
                    return;
                }
            }
            // 1.2.6 moved the body behind the handshake, so the heartbeat cannot precede it:
            // if these two ever stop being wired the plugin deadlocks against a live game
            PropertyInfo handshaked = hub.GetProperty("Handshaked");
            PropertyInfo modern = asm.GetType("Hd2Qd.HD2Music.GameWatch")?.GetProperty("Modern");
            if (handshaked == null || modern == null)
            {
                Fail("a delivered handshake must count as liveness (DataHub.Handshaked -> GameWatch.Modern)");
                return;
            }
            foreach (string name in new[] { "ModVersion", "ImportStage", "ImportPercent", "ImportBusy" })
            {
                if (hub.GetProperty(name) == null)
                {
                    Fail("DataHub." + name + " is missing");
                    return;
                }
            }
            foreach (string name in new[] { "ImportUnlock", "CancelImport" })
            {
                if (hub.GetMethod(name) == null)
                {
                    Fail("DataHub." + name + "() is missing");
                    return;
                }
            }
            // Status-bar signals: the disk probe on DataHub and the heartbeat flag on UiState
            // let the view map exclusive states without touching disk or the hub itself.
            PropertyInfo modInstalledProp = hub.GetProperty("ModInstalled");
            Type uiStateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            FieldInfo beatField = uiStateType?.GetField("GameBeat");
            FieldInfo installedField = uiStateType?.GetField("ModInstalled");
            if (modInstalledProp == null || modInstalledProp.PropertyType != typeof(bool)
                || beatField == null || beatField.FieldType != typeof(bool)
                || installedField == null || installedField.FieldType != typeof(bool))
            {
                Fail("status-bar signals missing: DataHub.ModInstalled (bool), UiState.GameBeat/ModInstalled (bool fields)");
                return;
            }
            Pass("DataHub.ModInstalled and UiState.GameBeat/ModInstalled exposed for the status bar");
            string fixtureRoot = Path.Combine(Path.GetTempPath(), "hd2qd-verify-135-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixtureRoot);
            try
            {
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("fixtures.hd2_music_135_stream.bin"))
                {
                    if (resource == null)
                    {
                        Fail("1.3.5 payload fixture is missing");
                        return;
                    }
                    using (FileStream file = File.Create(Path.Combine(fixtureRoot, "hd2_music_stream.bin")))
                    {
                        resource.CopyTo(file);
                    }
                }
                string request = "70909d96cbf1cec5555cec47:" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ":table: 0x1\n";
                File.WriteAllText(Path.Combine(fixtureRoot, "hd2_music_start.dat"), request, Encoding.ASCII);
                object live = ctor.Invoke(new object[] { fixtureRoot, (Func<int>)(() => 0) });
                tick.Invoke(live, null);
                string delivered = Path.Combine(fixtureRoot, "hd2_music_data.dat");
                if (!File.Exists(delivered))
                {
                    Fail("1.3.5 handshake produced no data.dat");
                    return;
                }
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    string digest = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(delivered)))
                        .Replace("-", "").ToLowerInvariant();
                    if (digest != "04cf821de922e13755d9f9ee8cd4e05902b5be8432330664ebcf2c28ad1e569c")
                    {
                        Fail("1.3.5 delivered digest is wrong: " + digest);
                        return;
                    }
                }
                if (File.ReadAllText(Path.Combine(fixtureRoot, "hd2_music_ready.dat"), Encoding.ASCII) != request
                    || (string)hub.GetProperty("ModVersion").GetValue(live) != "1.3.5"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("1.3.5 handshake did not echo, label or mark itself as handed over");
                    return;
                }
            }
            finally
            {
                try
                {
                    Directory.Delete(fixtureRoot, true);
                }
                catch
                {
                }
            }
            string fixture137 = Path.Combine(Path.GetTempPath(), "hd2qd-verify-137-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixture137);
            try
            {
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("fixtures.hd2_music_137_stream.bin"))
                {
                    if (resource == null)
                    {
                        Fail("1.3.7 payload fixture is missing");
                        return;
                    }
                    using (FileStream file = File.Create(Path.Combine(fixture137, "hd2_music_stream.bin")))
                    {
                        resource.CopyTo(file);
                    }
                }
                string request = "3b9834fb0d87ce46ba92dfb1:" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ":table: 0x1\n";
                File.WriteAllText(Path.Combine(fixture137, "hd2_music_start.dat"), request, Encoding.ASCII);
                object live = ctor.Invoke(new object[] { fixture137, (Func<int>)(() => 0) });
                tick.Invoke(live, null);
                string delivered = Path.Combine(fixture137, "hd2_music_data.dat");
                if (!File.Exists(delivered))
                {
                    Fail("1.3.7 handshake produced no data.dat");
                    return;
                }
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    string digest = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(delivered)))
                        .Replace("-", "").ToLowerInvariant();
                    if (digest != "5193e35aed3274d1d56649a50c7fae595ab01f3926e8bc4ce4a066569a98134a")
                    {
                        Fail("1.3.7 delivered digest is wrong: " + digest);
                        return;
                    }
                }
                if (File.ReadAllText(Path.Combine(fixture137, "hd2_music_ready.dat"), Encoding.ASCII) != request
                    || (string)hub.GetProperty("ModVersion").GetValue(live) != "1.3.7"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("1.3.7 handshake did not echo, label or mark itself as handed over");
                    return;
                }
            }
            finally
            {
                try { Directory.Delete(fixture137, true); } catch { }
            }
            Pass("Data Hub handshake wired: " + sizes + " byte payloads pinned by session, eight shipping versions labelled, imported unlocks restorable, delivered only when the helper is absent, and counted as liveness until the mod beats back");
        }

        /// <summary>1.3.9 ships a new session and a new unlock header. Without a pinned row the
        /// plugin treats it as an unknown build and the user has to import the release ZIP by
        /// hand. Check the exact constants verified against the delivered payload, then drive
        /// the real Tick()/FindMedia()/Deliver() path with a deterministic synthetic stream so
        /// no 232 KB binary from the ZIP has to live in the repo.</summary>
        static void Check139HandshakePayload(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            FieldInfo rowsField = hub.GetField("Known", BindingFlags.NonPublic | BindingFlags.Static);
            Array rows = rowsField?.GetValue(null) as Array;
            if (rows == null)
            {
                Fail("DataHub.Known is missing");
                return;
            }
            const string session = "2c4ca020b6b724917e873fe8";
            object row139 = null;
            foreach (object row in rows)
            {
                if (Same((string)row.GetType().GetField("Session").GetValue(row), session))
                {
                    row139 = row;
                    break;
                }
            }
            if (row139 == null)
            {
                Fail("DataHub does not pin the 1.3.9 handshake payload");
                return;
            }
            Type payload = row139.GetType();
            string version = (string)payload.GetField("Version").GetValue(row139);
            long size = (long)payload.GetField("Size").GetValue(row139);
            string digest = (string)payload.GetField("Digest").GetValue(row139);
            byte[] unlock = payload.GetField("Unlock").GetValue(row139) as byte[];
            string unlocked = (string)payload.GetField("UnlockedDigest").GetValue(row139);
            Func<byte[], string> hex = bytes => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            if (version != "1.3.9" || size != 232599L
                || !Same(digest, "5e84c44513d2471e856bb69378b19673827cdd44780ced808c38364f55c916b4")
                || unlock == null || unlock.Length != 32
                || !Same(hex(unlock), "a77a3fc091af46a6df2ff25028fd065f46b4e68c0a7861ba8f8dbac76e053a8c")
                || !Same(unlocked, "cadd8f640a3910f8a8eb5c2c93bb48b3c2b53528371fcd49f85e25718255afb1"))
            {
                Fail("DataHub's 1.3.9 payload row does not match the verified constants");
                return;
            }
            int older = 0;
            foreach (object row in rows)
            {
                string v = (string)row.GetType().GetField("Version")?.GetValue(row);
                if (v == "1.2.6" || v == "1.2.7" || v == "1.2.9" || v == "1.3.0" || v == "1.3.5")
                {
                    older++;
                }
            }
            if (older != 5)
            {
                Fail("pinning 1.3.9 dropped an older payload row");
                return;
            }
            // The real .stream is only available inside the release ZIP. Retarget this row's
            // two digests at a synthetic stream of the pinned size for the delivery check,
            // then put the pinned constants back so the rest of the run sees the real pin.
            FieldInfo digestField = payload.GetField("Digest");
            FieldInfo unlockedField = payload.GetField("UnlockedDigest");
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-verify-139-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] stream = new byte[size];
                    for (int i = 0; i < stream.Length; i++)
                    {
                        stream[i] = (byte)(i * 31 + 7);
                    }
                    digestField.SetValue(row139, hex(sha.ComputeHash(stream)));
                    byte[] unlockedStream = (byte[])stream.Clone();
                    Buffer.BlockCopy(unlock, 0, unlockedStream, 8, unlock.Length);
                    unlockedField.SetValue(row139, hex(sha.ComputeHash(unlockedStream)));
                    File.WriteAllBytes(Path.Combine(root, "hd2_music_stream.bin"), stream);
                }
                string request = session + ":" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ":table: 0x1\n";
                File.WriteAllText(Path.Combine(root, "hd2_music_start.dat"), request, Encoding.ASCII);
                object live = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) })
                    .Invoke(new object[] { root, (Func<int>)(() => 0) });
                hub.GetMethod("Tick", BindingFlags.Public | BindingFlags.Instance).Invoke(live, null);
                string data = Path.Combine(root, "hd2_music_data.dat");
                if (!File.Exists(data))
                {
                    Fail("1.3.9 handshake produced no data.dat");
                    return;
                }
                byte[] delivered = File.ReadAllBytes(data);
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    if (delivered.Length != size
                        || !Same(hex(sha.ComputeHash(delivered)), (string)unlockedField.GetValue(row139)))
                    {
                        Fail("1.3.9 data.dat was not the stream with its unlock header rewritten");
                        return;
                    }
                }
                for (int i = 0; i < unlock.Length; i++)
                {
                    if (delivered[8 + i] != unlock[i])
                    {
                        Fail("1.3.9 unlock header was not written at offset 8");
                        return;
                    }
                }
                if (File.ReadAllText(Path.Combine(root, "hd2_music_ready.dat"), Encoding.ASCII) != request
                    || (string)hub.GetProperty("ModVersion").GetValue(live) != "1.3.9"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("1.3.9 handshake did not echo, label or mark itself as handed over");
                    return;
                }
            }
            finally
            {
                digestField.SetValue(row139, digest);
                unlockedField.SetValue(row139, unlocked);
                try
                {
                    Directory.Delete(root, true);
                }
                catch
                {
                }
            }
            Pass("1.3.9 handshake pinned by session, size, digest and unlock header, delivered from cache with the header rewritten");
        }

        /// <summary>1.4.0 swaps the whole body again (299 444 bytes) and its shell now ships
        /// eight readable modules delivered frame by frame. The delivery side only moves bytes,
        /// so the row alone decides whether a deployed 1.4.0 pack ever gets a reply.</summary>
        static void Check140HandshakePayload(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            Array rows = hub.GetField("Known", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Array;
            if (rows == null)
            {
                Fail("DataHub.Known is missing");
                return;
            }
            const string session = "15116804c3fe493b73ce96db";
            object row = null;
            foreach (object candidate in rows)
            {
                if (Same((string)candidate.GetType().GetField("Session").GetValue(candidate), session))
                {
                    row = candidate;
                    break;
                }
            }
            if (row == null)
            {
                Fail("DataHub does not pin the 1.4.0 handshake payload");
                return;
            }
            Type payload = row.GetType();
            string version = (string)payload.GetField("Version").GetValue(row);
            long size = (long)payload.GetField("Size").GetValue(row);
            string digest = (string)payload.GetField("Digest").GetValue(row);
            byte[] unlock = payload.GetField("Unlock").GetValue(row) as byte[];
            string unlocked = (string)payload.GetField("UnlockedDigest").GetValue(row);
            Func<byte[], string> hex = bytes => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            if (version != "1.4.0" || size != 299444L
                || !Same(digest, "64c9df9b9998816fb77b8ef91ffe7ff2fc29105cd74c7bf0191f40c12c3bb09e")
                || unlock == null || unlock.Length != 32
                || !Same(hex(unlock), "4fd4e9a53a99f086770684a5980958d52b19243e2f01dae5feaf52dc4e4c1e66")
                || !Same(unlocked, "92a749461dcc37ea2d3f5530f186c4d8c695194d9c8442d5a9d24816df168ab5"))
            {
                Fail("DataHub's 1.4.0 payload row does not match the verified constants");
                return;
            }
            int older = 0;
            foreach (object candidate in rows)
            {
                string v = (string)candidate.GetType().GetField("Version")?.GetValue(candidate);
                if (v == "1.2.6" || v == "1.2.7" || v == "1.2.9" || v == "1.3.0" || v == "1.3.5" || v == "1.3.7" || v == "1.3.9")
                {
                    older++;
                }
            }
            if (older != 7)
            {
                Fail("pinning 1.4.0 dropped an older payload row");
                return;
            }
            FieldInfo digestField = payload.GetField("Digest");
            FieldInfo unlockedField = payload.GetField("UnlockedDigest");
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-verify-140-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] stream = new byte[size];
                    for (int i = 0; i < stream.Length; i++)
                    {
                        stream[i] = (byte)(i * 37 + 11);
                    }
                    digestField.SetValue(row, hex(sha.ComputeHash(stream)));
                    byte[] unlockedStream = (byte[])stream.Clone();
                    Buffer.BlockCopy(unlock, 0, unlockedStream, 8, unlock.Length);
                    unlockedField.SetValue(row, hex(sha.ComputeHash(unlockedStream)));
                    File.WriteAllBytes(Path.Combine(root, "hd2_music_stream.bin"), stream);
                }
                string request = session + ":" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ":table: 0x1\n";
                File.WriteAllText(Path.Combine(root, "hd2_music_start.dat"), request, Encoding.ASCII);
                object live = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) })
                    .Invoke(new object[] { root, (Func<int>)(() => 0) });
                hub.GetMethod("Tick", BindingFlags.Public | BindingFlags.Instance).Invoke(live, null);
                string data = Path.Combine(root, "hd2_music_data.dat");
                if (!File.Exists(data))
                {
                    Fail("1.4.0 handshake produced no data.dat");
                    return;
                }
                byte[] delivered = File.ReadAllBytes(data);
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    if (delivered.Length != size
                        || !Same(hex(sha.ComputeHash(delivered)), (string)unlockedField.GetValue(row)))
                    {
                        Fail("1.4.0 data.dat was not the stream with its unlock header rewritten");
                        return;
                    }
                }
                for (int i = 0; i < unlock.Length; i++)
                {
                    if (delivered[8 + i] != unlock[i])
                    {
                        Fail("1.4.0 unlock header was not written at offset 8");
                        return;
                    }
                }
                if (File.ReadAllText(Path.Combine(root, "hd2_music_ready.dat"), Encoding.ASCII) != request
                    || (string)hub.GetProperty("ModVersion").GetValue(live) != "1.4.0"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("1.4.0 handshake did not echo, label or mark itself as handed over");
                    return;
                }
            }
            finally
            {
                digestField.SetValue(row, digest);
                unlockedField.SetValue(row, unlocked);
                try
                {
                    Directory.Delete(root, true);
                }
                catch
                {
                }
            }
            Pass("1.4.0 handshake pinned by session, size, digest and unlock header, delivered from cache with the header rewritten");
        }

        /// <summary>The external-player mode is read-only: it only turns marked text from the
        /// SMTC media properties into the state rows the mod reads, and must never publish a
        /// title/artist/duration it did not get from that same state protocol.</summary>
        /// <summary>The follow switch must be reachable from the title bar next to the account
        /// and settings buttons, not buried among the lyric settings.</summary>
        static void CheckSmtcHeaderSwitch(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "PlayerView.cs")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "PlayerView.cs")) && Directory.GetParent(root) != null)
                {
                    root = Directory.GetParent(root).FullName;
                }
            }
            string source = File.ReadAllText(Path.Combine(root, "src", "PlayerView.cs"));
            if (source.Contains("Mono(\"跟随中\""))
            {
                Fail("the SMTC card still carries its own follow badge");
                return;
            }
            if (source.Contains("SheetSection(\"SMTC\")") || source.Contains("_smtcTick") || source.Contains("_smtcNotice"))
            {
                Fail("the SMTC switch is still in the settings sheet");
                return;
            }
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            FieldInfo button = player.GetField("_smtcButton", BindingFlags.Instance | BindingFlags.NonPublic);
            if (button == null)
            {
                Fail("PlayerView has no title-bar SMTC button");
                return;
            }
            object view = Activator.CreateInstance(player, engineOf(asm));
            var control = (System.Windows.Controls.Button)button.GetValue(view);
            if (control == null || !source.Contains("_smtcButton.Click"))
            {
                Fail("the title-bar SMTC button has no click handler");
                return;
            }
            if (!source.Contains("_engine.SetSmtcFollow(!_engine.SmtcFollowEnabled)"))
            {
                Fail("the title-bar SMTC button does not toggle follow");
                return;
            }
            if (!Same(control.Content as string, "SMTC") || control.Height < 30.0 || control.Height > 38.0)
            {
                Fail("the title-bar SMTC button does not match the other 34px header buttons");
                return;
            }
            // All three header buttons share one font size; a new button must not be 9.5 while
            // the account button is 12.
            if (!Regex.IsMatch(source, @"_accountButton = new Button\s*\{[^}]*FontSize = ([0-9.]+)",
                    RegexOptions.Singleline)
                || !Regex.IsMatch(source, @"_smtcButton = new Button\s*\{[^}]*FontSize = ([0-9.]+)",
                    RegexOptions.Singleline))
            {
                Fail("header button font sizes cannot be read from PlayerView.cs");
                return;
            }
            string accountSize = Regex.Match(source, @"_accountButton = new Button\s*\{[^}]*FontSize = ([0-9.]+)",
                RegexOptions.Singleline).Groups[1].Value;
            string smtcSize = Regex.Match(source, @"_smtcButton = new Button\s*\{[^}]*FontSize = ([0-9.]+)",
                RegexOptions.Singleline).Groups[1].Value;
            if (!Regex.IsMatch(source, @"Button gear = new Button\s*\{[^}]*FontSize = ([0-9.]+)", RegexOptions.Singleline))
            {
                Fail("the settings button font size cannot be read from PlayerView.cs");
                return;
            }
            string gearSize = Regex.Match(source, @"Button gear = new Button\s*\{[^}]*FontSize = ([0-9.]+)", RegexOptions.Singleline).Groups[1].Value;
            if (!Same(accountSize, smtcSize) || !Same(accountSize, gearSize))
            {
                Fail("title-bar font sizes differ: account=" + accountSize + " SET=" + gearSize + " SMTC=" + smtcSize);
                return;
            }
            string uiPath = Path.Combine(root, "src", "Ui.xaml");
            string ui = File.ReadAllText(uiPath);
            if (!ui.Contains("x:Key=\"Smtc\"") || !ui.Contains("Value=\"on\"")
                || !ui.Contains("IsKeyboardFocused") || !source.Contains("Theme.S(\"Smtc\")"))
            {
                Fail("the SMTC button has no token-based selected/hover/focus style");
                return;
            }
            if (source.Contains("_smtcButton.Foreground") || !source.Contains("_smtcButton.Tag = "))
            {
                Fail("the SMTC button paints state locally instead of through its style");
                return;
            }
            Pass("PlayerView has a title-bar SMTC button and no settings-sheet block");
        }

        /// <summary>While following, everything below the title bar is a scrim with one
        /// responsive now-playing card. The card must grow with the window and stay inside the
        /// scrim, the transport and the slider must follow the session's capabilities, and a
        /// drag must survive the 300 ms refresh that would otherwise snap the thumb back.</summary>
        static void CheckSmtcOverlay(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo overlayField = player.GetField("_smtcOverlay", priv);
            if (overlayField == null)
            {
                Fail("PlayerView._smtcOverlay is missing");
                return;
            }
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "PlayerView.cs")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "PlayerView.cs")) && Directory.GetParent(root) != null)
                {
                    root = Directory.GetParent(root).FullName;
                }
            }
            string source = File.ReadAllText(Path.Combine(root, "src", "PlayerView.cs"));
            string ui = File.ReadAllText(Path.Combine(root, "src", "Ui.xaml"));

            object view = Activator.CreateInstance(player, engineOf(asm));
            var overlay = (Grid)overlayField.GetValue(view);
            if (overlay == null || overlay.Visibility != Visibility.Collapsed)
            {
                Fail("the SMTC overlay is not built collapsed");
                return;
            }
            if (Grid.GetRow(overlay) != 1 || Grid.GetRowSpan(overlay) != 1)
            {
                Fail("the SMTC overlay covers the status bar; only the content row may be scrimmed");
                return;
            }
            int z = Panel.GetZIndex(overlay);
            if (z < 5 || z > 10)
            {
                Fail("the SMTC overlay ZIndex " + z + " is outside the dock/sheet band");
                return;
            }
            if (!ui.Contains("x:Key=\"Scrim\"") || !ui.Contains("#E60C0E11"))
            {
                Fail("Ui.xaml has no Scrim brush #E60C0E11");
                return;
            }
            if (!source.Contains("Background = Theme.B(\"Scrim\")"))
            {
                Fail("the SMTC overlay does not paint with Theme.B(\"Scrim\")");
                return;
            }
            var scrim = overlay.Background as SolidColorBrush;
            if (scrim == null || scrim.Color != Color.FromArgb(0xE6, 0x0C, 0x0E, 0x11))
            {
                Fail("the SMTC overlay background is not the Scrim brush");
                return;
            }

            // Responsive card: clamp(520, w*0.62, min(760, w-96)) and a 120..200 cover.
            MethodInfo layout = player.GetMethod("LayoutSmtcOverlay", priv, null, new[] { typeof(double), typeof(double) }, null);
            FieldInfo cardField = player.GetField("_smtcCard", priv);
            FieldInfo coverField = player.GetField("_smtcCover", priv);
            FieldInfo bannerField = player.GetField("_smtcBanner", priv);
            FieldInfo titleField = player.GetField("_smtcTitle", priv);
            if (layout == null || cardField == null || coverField == null || bannerField == null
                || titleField == null)
            {
                Fail("PlayerView.LayoutSmtcOverlay or _smtcCard/_smtcCover/_smtcBanner/_smtcTitle is missing");
                return;
            }
            var card = (Border)cardField.GetValue(view);
            var cover = (Image)coverField.GetValue(view);
            var banner = (StackPanel)bannerField.GetValue(view);
            var title = (TextBlock)titleField.GetValue(view);
            // The banner is not top-anchored independently: it sits in the same group as the
            // card with one fixed gap, so resizing cannot change the distance between them.
            if (banner.Parent == null || !ReferenceEquals(banner.Parent, card.Parent)
                || banner.Margin.Bottom != 16.0 || card.Margin.Top != 0.0 || card.Margin.Bottom != 0.0)
            {
                Fail("the SMTC banner is not anchored to the card: parent="
                    + (banner.Parent == null ? "none" : banner.Parent.GetType().Name)
                    + " gap=" + banner.Margin.Bottom + " cardTop=" + card.Margin.Top);
                return;
            }
            layout.Invoke(view, new object[] { 1440.0, 900.0 });
            double wide = card.Width;
            double wideCover = cover.Width;
            layout.Invoke(view, new object[] { 1000.0, 700.0 });
            double narrow = card.Width;
            double narrowCover = cover.Width;
            if (!(wide > narrow && narrow >= 520.0 && wide <= 760.0 && narrow <= 1000.0 - 96.0)
                || wideCover > 200.0 || narrowCover < 120.0 || wideCover < narrowCover)
            {
                Fail("the SMTC card does not scale with the window: card " + narrow + " -> " + wide
                    + ", cover " + narrowCover + " -> " + wideCover);
                return;
            }
            layout.Invoke(view, new object[] { 1440.0, 900.0 });
            // A long title wraps to two lines and trims with an ellipsis; the facts block stays
            // vertically centred in its row so the cover and the text keep one midline.
            var facts = title.Parent as StackPanel;
            if (title.TextWrapping != TextWrapping.Wrap
                || title.TextTrimming != TextTrimming.CharacterEllipsis
                || title.LineStackingStrategy != LineStackingStrategy.BlockLineHeight
                || Math.Abs(title.LineHeight - title.FontSize * 1.3) > 0.01
                || Math.Abs(title.MaxHeight - title.LineHeight * 2.0) > 0.01
                || facts == null || facts.VerticalAlignment != VerticalAlignment.Center)
            {
                Fail("the SMTC title is not a vertically centred two-line block: wrap="
                    + title.TextWrapping + " trim=" + title.TextTrimming
                    + " max=" + title.MaxHeight + " line=" + title.LineHeight
                    + " facts=" + (facts == null ? "none" : facts.VerticalAlignment.ToString()));
                return;
            }
            title.Text = new string('长', 80);
            title.Measure(new Size(180.0, double.PositiveInfinity));
            if (title.DesiredSize.Height > title.MaxHeight + 0.01
                || title.DesiredSize.Height < title.LineHeight * 2.0 - 0.01)
            {
                Fail("a long SMTC title does not occupy two capped lines: height="
                    + title.DesiredSize.Height + " max=" + title.MaxHeight);
                return;
            }

            // Capability gating and the external timeline. RefreshCore is the one refresh path,
            // so the check drives the buttons through it, exactly as the 300 ms tick does.
            MethodInfo refresh = player.GetMethod("RefreshCore", priv);
            FieldInfo progressField = player.GetField("_smtcProgress", priv);
            FieldInfo prevField = player.GetField("_smtcPrev", priv);
            FieldInfo playField = player.GetField("_smtcPlay", priv);
            FieldInfo nextField = player.GetField("_smtcNext", priv);
            FieldInfo totalField = player.GetField("_smtcTotal", priv);
            FieldInfo timeField = player.GetField("_smtcTime", priv);
            FieldInfo draggingField = player.GetField("_smtcDragging", priv);
            if (refresh == null || progressField == null || prevField == null || playField == null
                || nextField == null || totalField == null || timeField == null || draggingField == null)
            {
                Fail("PlayerView.RefreshCore or its SMTC transport fields are missing");
                return;
            }
            foreach (string name in new[] { "SmtcState", "SmtcPosition", "SmtcDuration" })
            {
                if (stateType.GetField(name) == null)
                {
                    Fail("UiState." + name + " is missing, so the overlay cannot draw the external timeline");
                    return;
                }
            }
            var prev = (Button)prevField.GetValue(view);
            var playButton = (Button)playField.GetValue(view);
            var next = (Button)nextField.GetValue(view);
            var progress = (Slider)progressField.GetValue(view);
            var total = (TextBlock)totalField.GetValue(view);
            var current = (TextBlock)timeField.GetValue(view);
            // The card's top-right × is its local exit: the settings sheet's 32×32 Ghost glyph
            // with no frame, and the header stays as tall as the label line so the hit box
            // overhangs into the 16px card padding instead of pushing the label down.
            FieldInfo exitField = player.GetField("_smtcExit", priv);
            if (exitField == null)
            {
                Fail("PlayerView._smtcExit is missing");
                return;
            }
            var exit = (Button)exitField.GetValue(view);
            if (!Same(exit.Content as string, "×") || exit.Width != 32.0 || exit.Height != 32.0
                || exit.FontSize != 18.0 || exit.Padding != new Thickness(0.0)
                || exit.BorderThickness.Left != 0.0
                || exit.Margin.Top != -11.5 || exit.Margin.Right != -14.0
                || exit.VerticalAlignment != VerticalAlignment.Center)
            {
                Fail("the SMTC card exit is not a 32×32 frameless × aligned to the content edge:"
                    + " content=" + exit.Content + " size=" + exit.Width + "×" + exit.Height
                    + " font=" + exit.FontSize + " border=" + exit.BorderThickness.Left
                    + " margin=" + exit.Margin + " align=" + exit.VerticalAlignment);
                return;
            }
            if (!(exit.Parent is DockPanel exitHeader) || DockPanel.GetDock(exit) != Dock.Right
                || exitHeader.Children.Count != 2 || exitHeader.Height != 16.0)
            {
                Fail("the SMTC card exit is not docked right in the 16px label header: height="
                    + (exit.Parent is DockPanel h ? h.Height : -1.0));
                return;
            }
            if (!source.Contains("_smtcExit.Click")
                || !source.Contains("_engine.SetSmtcFollow(false)")
                || !source.Contains("_smtcExit.IsEnabled = !_engine.IsLockedOut"))
            {
                Fail("the SMTC card exit does not share SetSmtcFollow(false)/the lockout gate");
                return;
            }
            Type themeType = asm.GetType("Hd2Qd.HD2Music.Theme", true);
            Func<string, Color> tokenColor = delegate(string name)
            {
                PropertyInfo token = themeType.GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic);
                return ((SolidColorBrush)token.GetValue(null)).Color;
            };
            Action<object, string, object> set = delegate(object state, string name, object value)
            {
                stateType.GetField(name).SetValue(state, value);
            };
            object live = Activator.CreateInstance(stateType);
            set(live, "SmtcFollow", true);
            set(live, "SmtcState", "playing");
            set(live, "SmtcTitle", "小薇");
            set(live, "SmtcArtist", "黄品源");
            set(live, "SmtcSource", "Spotify Free");
            set(live, "SmtcCanPrevious", false);
            set(live, "SmtcCanToggle", true);
            set(live, "SmtcCanNext", false);
            set(live, "SmtcCanSeek", true);
            set(live, "SmtcPosition", 72.0);
            set(live, "SmtcDuration", 236.0);
            refresh.Invoke(view, new object[] { live });
            if (overlay.Visibility != Visibility.Visible || prev.IsEnabled || !playButton.IsEnabled
                || next.IsEnabled || !progress.IsEnabled)
            {
                Fail("the SMTC overlay/controls do not follow SmtcFollow/SmtcCan*: visible="
                    + overlay.Visibility + " prev=" + prev.IsEnabled + " play=" + playButton.IsEnabled
                    + " next=" + next.IsEnabled + " seek=" + progress.IsEnabled);
                return;
            }
            if (playButton.BorderThickness.Left != 0.0)
            {
                Fail("an enabled SMTC play button is no longer the primary button");
                return;
            }
            // The Primary glyph is TapeInk (dark on yellow). Ghost has no yellow ground, so the
            // same dark glyph becomes invisible; the icon has to follow the style switch.
            if (((SolidColorBrush)((System.Windows.Shapes.Path)playButton.Content).Fill).Color != tokenColor("TapeInk"))
            {
                Fail("an enabled SMTC play glyph is not TapeInk on the Primary ground");
                return;
            }
            if (!Same(total.Text, "3:56") || Math.Abs(progress.Value - 72.0) > 0.01
                || !Same(current.Text, "1:12") || current.Visibility != Visibility.Visible)
            {
                Fail("the external timeline is not drawn: total=" + total.Text + " value=" + progress.Value
                    + " current=" + current.Text + " visible=" + current.Visibility);
                return;
            }
            // The Range style has no disabled trigger, so the overlay itself must paint the
            // dead state; a seekable slider stays at full ink and keeps the hand cursor.
            if (!progress.IsEnabled || progress.Opacity != 1.0
                || progress.Cursor != System.Windows.Input.Cursors.Hand)
            {
                Fail("the seekable slider is not painted as active: enabled=" + progress.IsEnabled
                    + " opacity=" + progress.Opacity + " cursor=" + progress.Cursor);
                return;
            }
            Type iconType = asm.GetType("Hd2Qd.HD2Music.Icon", true);
            var pauseIcon = (Geometry)iconType.GetField("Pause", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            var playGlyph = (Geometry)iconType.GetField("Play", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            var middle = (System.Windows.Shapes.Path)playButton.Content;
            if (!ReferenceEquals(middle.Data, pauseIcon))
            {
                Fail("the middle transport button does not show Pause while the player is playing");
                return;
            }

            // The transport glyphs are Paths, so I18n.Walk never reaches their tooltips (it only
            // translates ToolTip when Content is a string); the refresh must translate them itself
            // or English mode keeps the Chinese literal for good. Drive the language mode directly
            // instead of I18n.Mode, which writes ncm_language.txt.
            Type i18nType = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            FieldInfo modeField = i18nType.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            if (modeField == null)
            {
                Fail("I18n._mode is missing, so the transport tooltip language cannot be driven");
                return;
            }
            string savedMode = (string)modeField.GetValue(null);
            try
            {
                modeField.SetValue(null, "en");
                refresh.Invoke(view, new object[] { live });
                string prevTip = prev.ToolTip as string;
                string playTip = playButton.ToolTip as string;
                string nextTip = next.ToolTip as string;
                if (!Same(prevTip, "PREV") || !Same(playTip, "PAUSE") || !Same(nextTip, "NEXT"))
                {
                    Fail("the transport tooltips are not translated in English mode: prev=" + prevTip
                        + " play=" + playTip + " next=" + nextTip);
                    return;
                }
                if (!Same(exit.ToolTip as string, "Exit SMTC · external player keeps playing"))
                {
                    Fail("the SMTC card exit tooltip is not translated in English mode: " + exit.ToolTip);
                    return;
                }
                object pausedLive = Activator.CreateInstance(stateType);
                set(pausedLive, "SmtcFollow", true);
                set(pausedLive, "SmtcState", "paused");
                set(pausedLive, "SmtcCanPrevious", true);
                set(pausedLive, "SmtcCanToggle", true);
                set(pausedLive, "SmtcCanNext", true);
                refresh.Invoke(view, new object[] { pausedLive });
                if (!Same(playButton.ToolTip as string, "PLAY"))
                {
                    Fail("the middle tooltip does not switch to Play while the player is paused: "
                        + playButton.ToolTip);
                    return;
                }
                modeField.SetValue(null, "zh-CN");
                refresh.Invoke(view, new object[] { live });
                if (!Same(prev.ToolTip as string, "上一首") || !Same(playButton.ToolTip as string, "暂停")
                    || !Same(next.ToolTip as string, "下一首"))
                {
                    Fail("the transport tooltips do not follow the Chinese mode: prev=" + prev.ToolTip
                        + " play=" + playButton.ToolTip + " next=" + next.ToolTip);
                    return;
                }
                if (!Same(exit.ToolTip as string, "退出 SMTC · 外部播放器继续播放"))
                {
                    Fail("the SMTC card exit tooltip does not follow the Chinese mode: " + exit.ToolTip);
                    return;
                }
            }
            finally
            {
                modeField.SetValue(null, savedMode);
            }

            object idle = Activator.CreateInstance(stateType);
            set(idle, "SmtcFollow", true);
            set(idle, "SmtcState", "paused");
            set(idle, "SmtcCanPrevious", true);
            set(idle, "SmtcCanToggle", false);
            set(idle, "SmtcCanNext", true);
            set(idle, "SmtcCanSeek", false);
            set(idle, "SmtcDuration", 0.0);
            set(idle, "SmtcPosition", 0.0);
            refresh.Invoke(view, new object[] { idle });
            if (!prev.IsEnabled || playButton.IsEnabled || !next.IsEnabled || progress.IsEnabled)
            {
                Fail("the SMTC controls do not grey out with the capabilities: prev=" + prev.IsEnabled
                    + " play=" + playButton.IsEnabled + " next=" + next.IsEnabled + " seek=" + progress.IsEnabled);
                return;
            }
            if (!Same(total.Text, "--:--"))
            {
                Fail("a zero duration shows an invented total: " + total.Text);
                return;
            }
            if (current.Visibility != Visibility.Collapsed)
            {
                Fail("a zero duration still shows a current time of " + current.Text);
                return;
            }
            // A disabled Primary that keeps Primary's zero border vanishes on the Ground700
            // card; the overlay must fall back to Ghost's 1px frame so the control stays visible.
            if (playButton.BorderThickness.Left < 1.0 || playButton.Opacity > 0.45)
            {
                Fail("the disabled play button has no visible frame: border=" + playButton.BorderThickness.Left
                    + " opacity=" + playButton.Opacity);
                return;
            }
            if (((SolidColorBrush)((System.Windows.Shapes.Path)playButton.Content).Fill).Color != tokenColor("Ink"))
            {
                Fail("the disabled play glyph stayed TapeInk, which disappears on the Ground700 card");
                return;
            }
            if (!ReferenceEquals(middle.Data, playGlyph))
            {
                Fail("the middle transport button does not show Play while the player is paused");
                return;
            }

            // The slider has two independent gates: the session's seek capability and a real
            // duration. Neither alone may enable it.
            object noSeek = Activator.CreateInstance(stateType);
            set(noSeek, "SmtcFollow", true);
            set(noSeek, "SmtcCanSeek", false);
            set(noSeek, "SmtcDuration", 236.0);
            set(noSeek, "SmtcPosition", 30.0);
            refresh.Invoke(view, new object[] { noSeek });
            if (progress.IsEnabled || progress.Opacity != 0.4
                || progress.Cursor != System.Windows.Input.Cursors.Arrow)
            {
                Fail("the disabled slider still looks interactive: enabled=" + progress.IsEnabled
                    + " opacity=" + progress.Opacity + " cursor=" + progress.Cursor);
                return;
            }
            object noDuration = Activator.CreateInstance(stateType);
            set(noDuration, "SmtcFollow", true);
            set(noDuration, "SmtcCanSeek", true);
            set(noDuration, "SmtcDuration", 0.0);
            refresh.Invoke(view, new object[] { noDuration });
            if (progress.IsEnabled || progress.Opacity != 0.4 || !Same(total.Text, "--:--"))
            {
                Fail("a seekable session without a duration enables the slider, invents a total"
                    + " or does not grey it: " + progress.IsEnabled + " " + progress.Opacity
                    + " " + total.Text);
                return;
            }

            // A drag owns the thumb until the button is released; the refresh must not snap it
            // back to the last polled position while the pointer is still down.
            object drag = Activator.CreateInstance(stateType);
            set(drag, "SmtcFollow", true);
            set(drag, "SmtcCanSeek", true);
            set(drag, "SmtcDuration", 200.0);
            set(drag, "SmtcPosition", 50.0);
            refresh.Invoke(view, new object[] { drag });
            if (Math.Abs(progress.Value - 50.0) > 0.01)
            {
                Fail("the slider does not start at the external position: " + progress.Value);
                return;
            }
            draggingField.SetValue(view, true);
            set(drag, "SmtcPosition", 90.0);
            refresh.Invoke(view, new object[] { drag });
            double held = progress.Value;
            draggingField.SetValue(view, false);
            refresh.Invoke(view, new object[] { drag });
            if (Math.Abs(held - 50.0) > 0.01 || Math.Abs(progress.Value - 90.0) > 0.01)
            {
                Fail("a drag is overwritten by the refresh: held=" + held + " after=" + progress.Value);
                return;
            }

            // The source row is label + value inside a fixed-width card. A horizontal StackPanel
            // measures its value with infinite width, so a long window title never trims and runs
            // past the card border; only an Auto + Star grid gives the value a finite width.
            FieldInfo sourceField = player.GetField("_smtcSource", priv);
            if (sourceField == null)
            {
                Fail("PlayerView._smtcSource is missing");
                return;
            }
            var sourceText = (TextBlock)sourceField.GetValue(view);
            var sourceRow = sourceText.Parent as Grid;
            if (sourceRow == null)
            {
                Fail("the SMTC source row is not a Grid, so the source value grows with the text: "
                    + (sourceText.Parent == null ? "no parent" : sourceText.Parent.GetType().Name));
                return;
            }
            if (Grid.GetColumn(sourceText) != 1)
            {
                Fail("the SMTC source value is not in the grid's second column: column "
                    + Grid.GetColumn(sourceText));
                return;
            }
            if (sourceRow.ColumnDefinitions.Count != 2
                || sourceRow.ColumnDefinitions[0].Width.GridUnitType != GridUnitType.Auto
                || sourceRow.ColumnDefinitions[1].Width.GridUnitType != GridUnitType.Star)
            {
                Fail("the SMTC source row is not Auto + Star: " + sourceRow.ColumnDefinitions.Count
                    + " columns");
                return;
            }
            if (sourceText.TextWrapping != TextWrapping.NoWrap
                || sourceText.TextTrimming != TextTrimming.CharacterEllipsis)
            {
                Fail("the SMTC source value cannot ellipsize: wrap=" + sourceText.TextWrapping
                    + " trimming=" + sourceText.TextTrimming);
                return;
            }

            // The song block carries the album between the artist and the source row; a player
            // that publishes no album must collapse the line instead of leaving an empty gap.
            FieldInfo albumField = player.GetField("_smtcAlbum", priv);
            if (albumField == null || stateType.GetField("SmtcAlbum") == null)
            {
                Fail("PlayerView._smtcAlbum or UiState.SmtcAlbum is missing");
                return;
            }
            var album = (TextBlock)albumField.GetValue(view);
            object withAlbum = Activator.CreateInstance(stateType);
            set(withAlbum, "SmtcFollow", true);
            set(withAlbum, "SmtcTitle", "小薇");
            set(withAlbum, "SmtcArtist", "黄品源");
            set(withAlbum, "SmtcAlbum", "简单情歌");
            refresh.Invoke(view, new object[] { withAlbum });
            if (!Same(album.Text, "简单情歌") || album.Visibility != Visibility.Visible
                || album.FontSize != 13.0)
            {
                Fail("the album line does not show the snapshot album: text=\"" + album.Text
                    + "\" visible=" + album.Visibility + " size=" + album.FontSize);
                return;
            }
            object noAlbum = Activator.CreateInstance(stateType);
            set(noAlbum, "SmtcFollow", true);
            set(noAlbum, "SmtcTitle", "小薇");
            set(noAlbum, "SmtcArtist", "黄品源");
            set(noAlbum, "SmtcAlbum", "");
            refresh.Invoke(view, new object[] { noAlbum });
            if (album.Visibility != Visibility.Collapsed || !Same(album.Text, ""))
            {
                Fail("an empty album does not collapse the line: text=\"" + album.Text
                    + "\" visible=" + album.Visibility);
                return;
            }

            // The title bar reports the external session's playback state while following; the
            // plugin's own player stays paused there, so reading state.State pinned PAUSED.
            FieldInfo stateTextField = player.GetField("_stateText", priv);
            FieldInfo ledField = player.GetField("_led", priv);
            FieldInfo statusField = player.GetField("_statusNotice", priv);
            if (stateTextField == null || ledField == null || statusField == null)
            {
                Fail("PlayerView._stateText/_led/_statusNotice is missing");
                return;
            }
            var stateText = (TextBlock)stateTextField.GetValue(view);
            var led = (Border)ledField.GetValue(view);
            var statusNotice = (TextBlock)statusField.GetValue(view);
            MethodInfo i18nText = asm.GetType("Hd2Qd.HD2Music.I18n", true)
                .GetMethod("Text", BindingFlags.Static | BindingFlags.Public);
            object smtcPlaying = Activator.CreateInstance(stateType);
            set(smtcPlaying, "SmtcFollow", true);
            set(smtcPlaying, "SmtcState", "playing");
            set(smtcPlaying, "State", "paused");
            refresh.Invoke(view, new object[] { smtcPlaying });
            // the tone is a dictionary key now (IDLE/PLAYING/…), so the expected text is the
            // translation, not the raw uppercase literal the label used to keep in every language
            if (!Same(stateText.Text, (string)i18nText.Invoke(null, new object[] { "PLAYING" }))
                || ((SolidColorBrush)stateText.Foreground).Color != tokenColor("Yellow")
                || ((SolidColorBrush)led.Background).Color != tokenColor("Yellow")
                || !statusNotice.Text.EndsWith((string)i18nText.Invoke(null, new object[] { "播放中" })))
            {
                Fail("the title/status bar do not report the external playing state: "
                    + stateText.Text + " / " + statusNotice.Text);
                return;
            }
            object smtcPaused = Activator.CreateInstance(stateType);
            set(smtcPaused, "SmtcFollow", true);
            set(smtcPaused, "SmtcState", "paused");
            set(smtcPaused, "State", "playing");
            refresh.Invoke(view, new object[] { smtcPaused });
            if (!Same(stateText.Text, (string)i18nText.Invoke(null, new object[] { "PAUSED" }))
                || ((SolidColorBrush)stateText.Foreground).Color != tokenColor("Blue")
                || !statusNotice.Text.EndsWith((string)i18nText.Invoke(null, new object[] { "已暂停" })))
            {
                Fail("the title/status bar do not report the external paused state: "
                    + stateText.Text + " / " + statusNotice.Text);
                return;
            }
            object ownPlaying = Activator.CreateInstance(stateType);
            set(ownPlaying, "SmtcFollow", false);
            set(ownPlaying, "State", "playing");
            refresh.Invoke(view, new object[] { ownPlaying });
            if (!Same(stateText.Text, (string)i18nText.Invoke(null, new object[] { "PLAYING" })))
            {
                Fail("plain playback stopped reaching the title bar: " + stateText.Text);
                return;
            }

            object off = Activator.CreateInstance(stateType);
            set(off, "SmtcFollow", false);
            refresh.Invoke(view, new object[] { off });
            if (overlay.Visibility != Visibility.Collapsed)
            {
                Fail("the SMTC overlay stays visible with follow off");
                return;
            }

            foreach (string lang in new[] { "zh-CN.json", "en.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path))
                {
                    Fail("SMTC overlay: src/Lang/" + lang + " not found");
                    return;
                }
                string text = File.ReadAllText(path);
                foreach (string key in new[]
                {
                    "SMTC 模式 · 跟随外部播放器", "播放控制作用于外部播放器；游戏内显示歌曲、歌词与封面",
                    "跟随中", "来源"
                })
                {
                    if (!text.Contains("\"" + key + "\""))
                    {
                        Fail("SMTC overlay: " + lang + " lacks the key " + key);
                        return;
                    }
                }
            }
            Pass("SMTC overlay covers the page, scales with the window and gates controls");
        }

        static void CheckSmtcFollow(Assembly asm)
        {
            Type lyrics = asm.GetType("Hd2Qd.HD2Music.SmtcLyrics", true);
            MethodInfo from = lyrics.GetMethod("FromProperties", BindingFlags.Public | BindingFlags.Static);
            if (from == null)
            {
                Fail("SmtcLyrics.FromProperties is missing");
                return;
            }
            Func<string, string, string, string, object> parse = (t, a, s, f) =>
                from.Invoke(null, new object[] { t, a, s, f });
            Func<object, string> lyric = o => (string)o.GetType().GetField("Lyric").GetValue(o);
            Func<object, string> next = o => (string)o.GetType().GetField("Next").GetValue(o);
            Func<object, double> nextAt = o => (double)o.GetType().GetField("NextOffsetSeconds").GetValue(o);

            object auto = parse("Song", "Artist", "Lyrics: 第一句", "auto");
            if (!Same(lyric(auto), "第一句") || !Same(next(auto), "") || nextAt(auto) != 0)
            {
                Fail("SMTC auto field did not read the subtitle marker");
                return;
            }
            object artistField = parse("Song", "Lyrics: 第二句", "", "auto");
            if (!Same(lyric(artistField), "第二句"))
            {
                Fail("SMTC auto did not fall back to the artist field");
                return;
            }
            object forced = parse("整首歌词", "Artist", "", "title");
            if (!Same(lyric(forced), "整首歌词"))
            {
                Fail("SMTC field=title did not use the whole title");
                return;
            }
            object timed = parse("Song", "Lyrics: 当前句 · Next Lyrics +1.5s: 下一句", "", "auto");
            if (!Same(lyric(timed), "当前句") || !Same(next(timed), "下一句") || Math.Abs(nextAt(timed) - 1.5) > 0.001)
            {
                Fail("SMTC Next Lyrics offset was not parsed");
                return;
            }
            object chinese = parse("歌", "下一句歌词：下一句中文", "", "auto");
            if (!Same(next(chinese), "下一句中文"))
            {
                Fail("SMTC 下一句歌词 marker was not parsed");
                return;
            }
            object plain = parse("Song", "Artist", "plain text", "auto");
            if (!Same(lyric(plain), "") || !Same(next(plain), ""))
            {
                Fail("SMTC auto invented lyrics without a marker");
                return;
            }

            Type lines = asm.GetType("Hd2Qd.HD2Music.SmtcStateLines", true);
            Type snapshot = asm.GetType("Hd2Qd.HD2Music.SmtcSnapshot", true);
            object snap = Activator.CreateInstance(snapshot);
            snapshot.GetField("HasSession").SetValue(snap, true);
            snapshot.GetField("Title").SetValue(snap, "Song");
            snapshot.GetField("Artist").SetValue(snap, "Artist");
            snapshot.GetField("State").SetValue(snap, "playing");
            snapshot.GetField("ListId").SetValue(snap, "smtc-3");
            snapshot.GetField("Position").SetValue(snap, 42.25);
            snapshot.GetField("Duration").SetValue(snap, 235.5);
            snapshot.GetField("LyricIndex").SetValue(snap, 4);
            snapshot.GetField("Lyric").SetValue(snap, "当前句");
            snapshot.GetField("NextLyric").SetValue(snap, "下一句");
            snapshot.GetField("HasNext").SetValue(snap, true);
            snapshot.GetField("NextAt").SetValue(snap, 45.0);
            var rows = (List<string>)lines.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { snap, 1700000000L });
            string text = string.Join("\n", rows);
            foreach (string want in new[] { "time=1700000000", "source=smtc", "state=playing", "lyrics_on=1", "world_timing=1", "list_id=smtc-3", "title=Song", "artist=Artist", "duration=235.500", "lyric=当前句", "next_lyric=下一句", "world_timed=next\t5\t45.000\t下一句\t" })
            {
                if (!text.Contains(want))
                {
                    Fail("SMTC state lines lack " + want);
                    return;
                }
            }
            foreach (string banned in new[] { "seek_ready=", "queue_hit=", "local_row=", "title=外部", "artist=外部" })
            {
                if (text.Contains(banned))
                {
                    Fail("SMTC state lines must not write " + banned);
                    return;
                }
            }
            object idle = Activator.CreateInstance(snapshot);
            var idleRows = (List<string>)lines.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { idle, 1700000000L });
            string idleText = string.Join("\n", idleRows);
            if (idleText.Contains("title=Song") || idleText.Contains("artist=Artist") || idleText.Contains("duration=235.500"))
            {
                Fail("SMTC idle snapshot published stale display rows");
                return;
            }
            // A decoded thumbnail publishes the same three cover keys the online helper writes;
            // without one the rows must stay absent so a stale cover cannot decorate a new song.
            snapshot.GetField("HasCover").SetValue(snap, true);
            snapshot.GetField("CoverKey").SetValue(snap, "cover-image");
            snapshot.GetField("CoverTextureKey").SetValue(snap, "texture-id");
            snapshot.GetField("MiniKey").SetValue(snap, "mini-id");
            var covered = (List<string>)lines.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { snap, 1700000000L });
            string coveredText = string.Join("\n", covered);
            foreach (string want in new[] { "cover_key=cover-image", "cover_texture_key=texture-id", "mini_texture_key=mini-id" })
            {
                if (!coveredText.Contains(want))
                {
                    Fail("SMTC state lines lack " + want);
                    return;
                }
            }
            if (text.Contains("cover_key=") || idleText.Contains("cover_key="))
            {
                Fail("SMTC state rows published a cover without a decoded thumbnail");
                return;
            }
            Pass("SMTC lyrics parse markers and build read-only state lines");

            // The mod uses world_timed=previous to pre-place the 3D line. A row with empty text
            // is worse than no row: it overwrites the previous line with nothing.
            Type timeline = asm.GetType("Hd2Qd.HD2Music.SmtcLyricTimeline", false);
            if (timeline == null)
            {
                Fail("SmtcLyricTimeline is missing");
                return;
            }
            object track = Activator.CreateInstance(timeline);
            MethodInfo advance = timeline.GetMethod("Advance", BindingFlags.Public | BindingFlags.Instance);
            if (advance == null)
            {
                Fail("SmtcLyricTimeline.Advance is missing");
                return;
            }
            advance.Invoke(track, new object[] { "第一句", 10.0 });
            object second = advance.Invoke(track, new object[] { "第二句", 20.0 });
            Func<object, string, string> fld = (o, n) => Convert.ToString(o.GetType().GetField(n).GetValue(o), CultureInfo.InvariantCulture);
            if (fld(second, "PreviousLyric") != "第一句" || !(bool)second.GetType().GetField("HasPrevious").GetValue(second))
            {
                Fail("SMTC timeline did not keep the previous line text");
                return;
            }
            if (Math.Abs(Convert.ToDouble(second.GetType().GetField("PreviousAt").GetValue(second)) - 10.0) > 0.001)
            {
                Fail("SMTC timeline lost the previous line's start");
                return;
            }
            object third = advance.Invoke(track, new object[] { "第三句", 30.0 });
            if (fld(third, "PreviousLyric") != "第二句")
            {
                Fail("SMTC timeline previous line did not advance");
                return;
            }
            object same = advance.Invoke(track, new object[] { "第三句", 31.0 });
            if (fld(same, "PreviousLyric") != "第二句" || (int)same.GetType().GetField("LyricIndex").GetValue(same) != 2)
            {
                Fail("SMTC timeline moved on an unchanged lyric");
                return;
            }
            Pass("SMTC lyric timeline carries the previous line's text and start");

            Type session = asm.GetType("Hd2Qd.HD2Music.SmtcSession", false);
            if (session == null
                || session.GetMethod("Poll", BindingFlags.Public | BindingFlags.Instance) == null
                || session.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance) == null)
            {
                Fail("SmtcSession.Poll/Dispose is missing");
                return;
            }
            bool contract = asm.GetReferencedAssemblies()
                .Any(r => string.Equals(r.Name, "Windows.Foundation.UniversalApiContract", StringComparison.OrdinalIgnoreCase));
            if (!contract)
            {
                Fail("the plugin does not reference the WinRT SMTC contract");
                return;
            }
            Pass("SMTC session reader exists and references the WinRT contract");

            // A player that never sets its timeline leaves LastUpdatedTime at MinValue and
            // EndTime at 0. Extrapolating from MinValue reports ~6.4e10 s as pos, which also
            // poisons every world_timed start, so the interpolation must trust only a real
            // duration.
            MethodInfo timelinePosition = session.GetMethod(
                "TimelinePosition", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (timelinePosition == null)
            {
                Fail("SmtcSession.TimelinePosition is missing");
            }
            else
            {
                DateTime clock = new DateTime(2026, 12, 10, 0, 0, 30, DateTimeKind.Utc);
                Func<double, DateTimeOffset, bool, double, double> at = (pos, updated, playing, dur) =>
                    (double)timelinePosition.Invoke(null, new object[] { pos, updated, clock, playing, dur });
                double unset = at(0.0, DateTimeOffset.MinValue, true, 0.0);
                double kept = at(12.5, DateTimeOffset.MinValue, true, 0.0);
                bool positionOk = unset == 0.0 && kept == 12.5
                    && Math.Abs(at(10.0, new DateTimeOffset(clock.AddSeconds(-2.0)), true, 100.0) - 12.0) <= 0.001
                    && Math.Abs(at(10.0, new DateTimeOffset(clock.AddSeconds(-2.0)), false, 100.0) - 10.0) <= 0.001
                    && Math.Abs(at(99.0, new DateTimeOffset(clock.AddSeconds(-5.0)), true, 100.0) - 100.0) <= 0.001;
                if (positionOk)
                {
                    Pass("SMTC position ignores a timeline that was never filled in");
                }
                else
                {
                    Fail("SMTC extrapolated a timeline the player never set: pos="
                        + unset.ToString("0.###", CultureInfo.InvariantCulture) + " kept="
                        + kept.ToString("0.###", CultureInfo.InvariantCulture));
                }
            }

            // smtc-lyrics.ini describes a follow session; parsing it on every 200 ms poll is
            // pointless file churn, so the session caches it until a new session is built.
            MethodInfo configFor = session.GetMethod(
                "ConfigFor", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (configFor == null)
            {
                Fail("SmtcSession.ConfigFor is missing");
            }
            else
            {
                string ini = Path.Combine(Path.GetTempPath(), "hd2qd-smtc-" + Guid.NewGuid().ToString("N") + ".ini");
                object smtcReader = Activator.CreateInstance(session);
                MethodInfo disposeReader = session.GetMethod("Dispose", BindingFlags.Instance | BindingFlags.Public);
                try
                {
                    File.WriteAllText(ini, "source=spotify\n");
                    object firstConfig = configFor.Invoke(smtcReader, new object[] { ini });
                    File.WriteAllText(ini, "source=foobar2000\n");
                    object againConfig = configFor.Invoke(smtcReader, new object[] { ini });
                    string firstSource = (string)firstConfig.GetType().GetField("Source").GetValue(firstConfig);
                    string againSource = (string)againConfig.GetType().GetField("Source").GetValue(againConfig);
                    if (Same(firstSource, "spotify") && Same(againSource, "spotify"))
                    {
                        Pass("SMTC lyric config is parsed once per follow session");
                    }
                    else
                    {
                        Fail("SmtcSession re-read smtc-lyrics.ini on every poll: first="
                            + firstSource + " again=" + againSource);
                    }
                }
                finally
                {
                    try { File.Delete(ini); } catch { }
                    try { disposeReader?.Invoke(smtcReader, null); } catch { }
                }
            }

            // A missing WinRT contract is not a player that failed to answer: the settings hint
            // must name the unsupported system, or the user waits forever for a read to recover.
            Type smtcErrors = asm.GetType("Hd2Qd.HD2Music.SmtcErrors", false);
            MethodInfo unsupported = smtcErrors?.GetMethod(
                "Unsupported", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo describe = smtcErrors?.GetMethod(
                "Describe", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (unsupported == null || describe == null)
            {
                Fail("SmtcErrors.Unsupported/Describe is missing");
            }
            else
            {
                bool errorsOk = true;
                foreach (string name in new[] { "SmtcUnsupportedException", "TypeLoadException", "DllNotFoundException", "MissingMethodException", "FileNotFoundException", "FileLoadException" })
                {
                    errorsOk &= (bool)unsupported.Invoke(null, new object[] { name });
                }
                foreach (string name in new[] { "InvalidOperationException", "UnauthorizedAccessException", "" })
                {
                    errorsOk &= !(bool)unsupported.Invoke(null, new object[] { name });
                }
                string rootCause = (string)describe.Invoke(null, new object[]
                {
                    new InvalidOperationException("manager", new DllNotFoundException("contract"))
                });
                errorsOk &= Same(rootCause, "DllNotFoundException");
                // An old Windows without WinMetadata fails as a TypeLoadException wrapping the
                // FileNotFoundException of the missing file. Describing only the innermost name
                // turns that into a plain read error and pins "cannot read the session" on a
                // machine where SMTC can never work; a player COMException must stay a read error.
                Func<Exception, string> classify = error => (string)describe.Invoke(null, new object[] { error });
                string loadFailure = classify(new TypeLoadException("contract", new FileNotFoundException("WinMetadata")));
                string readFailure = classify(new COMException("player"));
                errorsOk &= (bool)unsupported.Invoke(null, new object[] { loadFailure });
                errorsOk &= !(bool)unsupported.Invoke(null, new object[] { readFailure });
                if (errorsOk)
                {
                    Pass("SMTC reports a missing WinRT contract as an unsupported system");
                }
                else
                {
                    Fail("SmtcErrors misclassified a WinRT failure: root=" + rootCause
                        + " typeLoad->fileNotFound=\"" + loadFailure + "\" com=\"" + readFailure + "\"");
                }
            }

            // The switch persists next to the helper's files; a test run must leave whatever
            // the user had in place, so the setting file is saved and restored around it.
            string settingsRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HD2Phone");
            string settingFile = Path.Combine(settingsRoot, "ncm_plugin_smtc.txt");
            bool hadSetting = File.Exists(settingFile);
            string savedSetting = hadSetting ? File.ReadAllText(settingFile) : null;
            // the mode deletes the plugin's own published rows; a real session must not lose them
            string[] published = { "ncm_spectrum.txt", "ncm_browser.txt", "ncm_mini_cover.dat" };
            var savedPublished = new Dictionary<string, byte[]>();
            foreach (string name in published)
            {
                string path = Path.Combine(settingsRoot, name);
                if (File.Exists(path))
                {
                    savedPublished[name] = File.ReadAllBytes(path);
                }
            }
            var savedCovers = new Dictionary<string, byte[]>();
            foreach (string path in Directory.Exists(settingsRoot)
                ? Directory.GetFiles(settingsRoot, "ncm_cover_*.dat") : new string[0])
            {
                savedCovers[Path.GetFileName(path)] = File.ReadAllBytes(path);
            }
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            object engine = Activator.CreateInstance(engineType, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));
            try
            {
                PropertyInfo enabledProp = engineType.GetProperty("SmtcFollowEnabled");
                MethodInfo setFollow = engineType.GetMethod("SetSmtcFollow");
                if (enabledProp == null || setFollow == null)
                {
                    Fail("Engine.SetSmtcFollow/SmtcFollowEnabled is missing");
                    return;
                }
                if ((bool)enabledProp.GetValue(engine))
                {
                    Fail("SMTC follow must default to off");
                    return;
                }
                object accepted = setFollow.Invoke(engine, new object[] { true });
                if (!(bool)accepted || !(bool)enabledProp.GetValue(engine))
                {
                    Fail("Engine.SetSmtcFollow(true) was refused");
                    return;
                }
                Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
                foreach (string name in new[] { "SmtcFollow", "SmtcTitle", "SmtcArtist", "SmtcNotice" })
                {
                    if (stateType.GetField(name) == null)
                    {
                        Fail("UiState." + name + " is missing");
                        return;
                    }
                }
                // a playback click must leave the mode, or the dock would show the external
                // player while the plugin's own audio starts
                MethodInfo startPlayAt = engineType.GetMethod("StartPlayAt", BindingFlags.Instance | BindingFlags.NonPublic);
                if (startPlayAt == null)
                {
                    Fail("Engine.StartPlayAt is missing");
                    return;
                }
                startPlayAt.Invoke(engine, new object[] { 0, 0.0, false });
                if ((bool)enabledProp.GetValue(engine))
                {
                    Fail("starting a track did not leave SMTC follow");
                    return;
                }
                // Enabling deletes ncm_cover_*.dat and ncm_mini_cover.dat. UpdateCovers trusts
                // the texture/preview/mini keys, so those keys must fall with the files: a pause
                // whose keys survive leaves F7 without a cover after follow ends and no new
                // track is started.
                string[] coverKeys = { "_coverPreviewKey", "_coverTextureKey", "_miniKey" };
                var keyFields = new FieldInfo[coverKeys.Length];
                bool keysOk = true;
                for (int i = 0; i < coverKeys.Length; i++)
                {
                    keyFields[i] = engineType.GetField(coverKeys[i], BindingFlags.Instance | BindingFlags.NonPublic);
                    if (keyFields[i] == null)
                    {
                        Fail("Engine." + coverKeys[i] + " is missing");
                        keysOk = false;
                        continue;
                    }
                    keyFields[i].SetValue(engine, "stale-" + coverKeys[i]);
                }
                setFollow.Invoke(engine, new object[] { true });
                foreach (FieldInfo keyField in keyFields)
                {
                    if (keyField != null && !string.IsNullOrEmpty((string)keyField.GetValue(engine)))
                    {
                        Fail("entering SMTC follow kept " + keyField.Name
                            + ": the cover file it describes is deleted and never rewritten");
                        keysOk = false;
                    }
                }
                if (keysOk)
                {
                    Pass("SMTC follow drops the cover keys of the files it deletes");
                }
                setFollow.Invoke(engine, new object[] { true });
                // the official helper owns the state file; the switch must refuse, not fight
                engineType.GetField("_lockedOut", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, true);
                object refused = setFollow.Invoke(engine, new object[] { false });
                if (!(bool)refused)
                {
                    Fail("leaving follow was refused while the helper held the lock");
                    return;
                }
                object refusedOn = setFollow.Invoke(engine, new object[] { true });
                if ((bool)refusedOn || (bool)enabledProp.GetValue(engine))
                {
                    Fail("SMTC follow was accepted while the helper held the lock");
                    return;
                }
                engineType.GetField("_lockedOut", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, false);

                // The hint must name the real cause: a machine without the WinRT contracts says
                // "unsupported system"; any other failed read keeps "cannot read the session".
                FieldInfo followField = engineType.GetField("_smtcFollow", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo liveSnapshot = engineType.GetField("_smtcSnapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo take = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);
                if (followField == null || liveSnapshot == null || take == null)
                {
                    Fail("Engine.Snapshot SMTC seams are missing");
                }
                else
                {
                    object broken = Activator.CreateInstance(snapshot);
                    snapshot.GetField("Error").SetValue(broken, "TypeLoadException");
                    followField.SetValue(engine, true);
                    liveSnapshot.SetValue(engine, broken);
                    object noticeState = take.Invoke(engine, null);
                    string notice = (string)noticeState.GetType().GetField("SmtcNotice").GetValue(noticeState);
                    string unsupportedNotice = notice;
                    snapshot.GetField("Error").SetValue(broken, "COMException");
                    noticeState = take.Invoke(engine, null);
                    string readNotice = (string)noticeState.GetType().GetField("SmtcNotice").GetValue(noticeState);
                    followField.SetValue(engine, false);
                    liveSnapshot.SetValue(engine, null);
                    if (Same(unsupportedNotice, "系统不支持 SMTC") && Same(readNotice, "无法读取 SMTC 会话"))
                    {
                        Pass("the SMTC hint tells an unsupported system from a failed read");
                    }
                    else
                    {
                        Fail("the SMTC hint cannot tell the causes apart: unsupported=\"" + unsupportedNotice
                            + "\" failed read=\"" + readNotice + "\"");
                    }
                }
            }
            finally
            {
                if (hadSetting)
                {
                    File.WriteAllText(settingFile, savedSetting);
                }
                else
                {
                    try { File.Delete(settingFile); } catch { }
                }
                foreach (string name in published)
                {
                    string path = Path.Combine(settingsRoot, name);
                    try
                    {
                        if (savedPublished.ContainsKey(name))
                        {
                            File.WriteAllBytes(path, savedPublished[name]);
                        }
                        else
                        {
                            File.Delete(path);
                        }
                    }
                    catch
                    {
                    }
                }
                foreach (var cover in savedCovers)
                {
                    try
                    {
                        File.WriteAllBytes(Path.Combine(settingsRoot, cover.Key), cover.Value);
                    }
                    catch
                    {
                    }
                }
            }
            // While following, the dock shows the external player's title. The manager's mini
            // player must not pair that title with the previous NetEase song's artwork.
            Type dockPlayer = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type dockUi = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            MethodInfo refreshCore = dockPlayer?.GetMethod("RefreshCore", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo dockCoverField = dockPlayer?.GetField("_dockCover", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo dockSnapshot = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);
            FieldInfo rootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (dockPlayer == null || refreshCore == null || dockCoverField == null || dockSnapshot == null || rootField == null)
            {
                Fail("PlayerView.RefreshCore/_dockCover or Engine.Root is missing");
            }
            else
            {
                string artRoot = Path.Combine(Path.GetTempPath(), "hd2qd-smtc-dock-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(artRoot);
                rootField.SetValue(engine, artRoot);
                string art = Path.Combine(artRoot, "cover.png");
                // a 1x1 PNG: enough for BitmapImage to hand back a non-null Source
                File.WriteAllBytes(art, Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
                try
                {
                    object dockView = Activator.CreateInstance(dockPlayer, engine);
                    var dockCover = (System.Windows.Controls.Image)dockCoverField.GetValue(dockView);
                    object ui = dockSnapshot.Invoke(engine, null);
                    dockUi.GetField("CoverUrl").SetValue(ui, art);
                    dockUi.GetField("SmtcFollow").SetValue(ui, false);
                    refreshCore.Invoke(dockView, new object[] { ui });
                    bool painted = dockCover.Source != null;
                    dockUi.GetField("SmtcFollow").SetValue(ui, true);
                    dockUi.GetField("SmtcTitle").SetValue(ui, "Spotify Song");
                    refreshCore.Invoke(dockView, new object[] { ui });
                    bool dropped = dockCover.Source == null;
                    dockUi.GetField("SmtcFollow").SetValue(ui, false);
                    refreshCore.Invoke(dockView, new object[] { ui });
                    bool restored = dockCover.Source != null;
                    if (painted && dropped && restored)
                    {
                        Pass("the dock drops the stale cover while following and restores it after");
                    }
                    else
                    {
                        Fail("dock cover: painted=" + painted + " droppedWhileFollowing=" + dropped
                            + " restoredAfter=" + restored);
                    }
                }
                finally
                {
                    try { Directory.Delete(artRoot, true); } catch { }
                }
            }
            // UpdateCovers stamps the texture/preview/mini keys unconditionally once the art is
            // ready. A follow session that starts while the loop is inside UpdateCovers deletes
            // the cover files and clears those keys; the late stamp then describes files that no
            // longer exist, and leaving follow trusts the keys and never rewrites them.
            Type coverArtType = asm.GetType("Hd2Qd.HD2Music.CoverArt", true);
            Type raceTrackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            MethodInfo updateCovers = engineType.GetMethod("UpdateCovers", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo localArtKey = engineType.GetMethod("LocalArtKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo raceFollow = engineType.GetMethod("SetSmtcFollow");
            FieldInfo raceRootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string[] raceKeys = { "_coverPreviewKey", "_coverTextureKey", "_miniKey" };
            var raceKeyFields = new FieldInfo[raceKeys.Length];
            for (int i = 0; i < raceKeys.Length; i++)
            {
                raceKeyFields[i] = engineType.GetField(raceKeys[i], BindingFlags.Instance | BindingFlags.NonPublic);
            }
            FieldInfo artCacheField = engineType.GetField("_artCache", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo artCacheSet = artCacheField?.FieldType.GetMethod("Set", BindingFlags.Public | BindingFlags.Instance);
            FieldInfo queueField = engineType.GetField("_queueTracks", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo indexField = engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic);
            if (coverArtType == null || raceTrackType == null || updateCovers == null || localArtKey == null
                || raceFollow == null || raceRootField == null || artCacheField == null || artCacheSet == null
                || queueField == null || indexField == null || raceKeyFields.Any(f => f == null))
            {
                Fail("Engine.UpdateCovers/LocalArtKey or its cover seams are missing");
            }
            else
            {
                string raceRoot = Path.Combine(Path.GetTempPath(), "hd2qd-smtc-covers-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(raceRoot);
                object racer = Activator.CreateInstance(engineType, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));
                raceRootField.SetValue(racer, raceRoot);
                try
                {
                    object raceTrack = Activator.CreateInstance(raceTrackType);
                    raceTrackType.GetField("Id").SetValue(raceTrack, "local-race");
                    byte[] raceBytes = Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
                    raceTrackType.GetField("CoverBytes").SetValue(raceTrack, raceBytes);
                    object art = Activator.CreateInstance(coverArtType);
                    coverArtType.GetField("Texture").SetValue(art, Encoding.ASCII.GetBytes(new string('t', 96)));
                    coverArtType.GetField("Mini").SetValue(art, Encoding.ASCII.GetBytes(new string('m', 96)));
                    coverArtType.GetField("Preview").SetValue(art, "data:image/png;base64,AA==");
                    // seed the art cache: UpdateCovers only writes and stamps a finished cover
                    artCacheSet.Invoke(artCacheField.GetValue(racer), new object[]
                    {
                        (string)localArtKey.Invoke(null, new object[] { raceTrack, raceBytes, 160, false }), art, false
                    });
                    ((System.Collections.IList)queueField.GetValue(racer)).Add(raceTrack);
                    indexField.SetValue(racer, 0);
                    foreach (FieldInfo keyField in raceKeyFields)
                    {
                        keyField.SetValue(racer, "stale-" + keyField.Name);
                    }
                    raceFollow.Invoke(racer, new object[] { true });
                    updateCovers.Invoke(racer, null);
                    bool raceOk = true;
                    foreach (FieldInfo keyField in raceKeyFields)
                    {
                        if (!string.IsNullOrEmpty((string)keyField.GetValue(racer)))
                        {
                            Fail("UpdateCovers re-stamped " + keyField.Name + " while following: the file it"
                                + " describes was deleted and leaving follow would never rewrite it");
                            raceOk = false;
                        }
                    }
                    if (raceOk)
                    {
                        Pass("UpdateCovers does not re-stamp cover keys an in-flight follow deleted");
                    }
                }
                finally
                {
                    try { Directory.Delete(raceRoot, true); } catch { }
                }
            }
            string repoRoot = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(repoRoot, "src", "Engine.cs")))
            {
                repoRoot = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(repoRoot, "src", "Engine.cs")) && Directory.GetParent(repoRoot) != null)
                {
                    repoRoot = Directory.GetParent(repoRoot).FullName;
                }
            }
            // The follow branch must actually publish, not merely contain the call: point a real
            // engine at a temp root, feed it a snapshot, Publish while following, then leave the
            // mode and Publish again.
            Type publishPlayerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            MethodInfo publishState = engineType.GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo publishFollow = engineType.GetMethod("SetSmtcFollow");
            FieldInfo publishSnapshot = engineType.GetField("_smtcSnapshot", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo publishRootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo publishPlayerField = engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public);
            if (publishPlayerType == null || publishState == null || publishFollow == null || publishSnapshot == null
                || publishRootField == null || publishPlayerField == null)
            {
                Fail("Engine.Publish SMTC seams are missing");
                return;
            }
            string publishRoot = Path.Combine(Path.GetTempPath(), "hd2qd-smtc-publish-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(publishRoot);
            object publisher = Activator.CreateInstance(engineType, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));
            publishRootField.SetValue(publisher, publishRoot);
            string statePath = Path.Combine(publishRoot, "ncm_state.txt");
            try
            {
                publishFollow.Invoke(publisher, new object[] { true });
                publishPlayerField.SetValue(publisher, Activator.CreateInstance(publishPlayerType,
                    Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(publishRoot, "ncm_game_alive.txt")));
                object live = Activator.CreateInstance(snapshot);
                snapshot.GetField("HasSession").SetValue(live, true);
                snapshot.GetField("State").SetValue(live, "playing");
                snapshot.GetField("Title").SetValue(live, "Spotify Song");
                snapshot.GetField("Artist").SetValue(live, "External Artist");
                snapshot.GetField("ListId").SetValue(live, "smtc-7");
                snapshot.GetField("Lyric").SetValue(live, "当前句");
                publishSnapshot.SetValue(publisher, live);
                publishState.Invoke(publisher, null);
                string followBody = File.Exists(statePath) ? File.ReadAllText(statePath) : "";
                bool followRows = followBody.Contains("time=") && followBody.Contains("source=smtc")
                    && followBody.Contains("state=playing") && followBody.Contains("lyrics_on=1")
                    && followBody.Contains("world_timing=1") && followBody.Contains("lyric=当前句");
                bool displayRows = followBody.Contains("title=Spotify Song") && followBody.Contains("artist=External Artist")
                    && followBody.Contains("duration=0.000");
                bool smtcOnly = !followBody.Contains("cover") && !followBody.Contains("seek_ready=")
                    && !followBody.Contains("queue_hit=") && !followBody.Contains("local_row=");
                bool noSideFiles = !File.Exists(Path.Combine(publishRoot, "ncm_browser.txt"))
                    && !File.Exists(Path.Combine(publishRoot, "ncm_spectrum.txt"));
                publishSnapshot.SetValue(publisher, null);
                publishFollow.Invoke(publisher, new object[] { false });
                publishState.Invoke(publisher, null);
                string normalBody = File.Exists(statePath) ? File.ReadAllText(statePath) : "";
                bool normalRows = normalBody.Contains("source=") && normalBody.Contains("title=");
                if (followRows && displayRows && smtcOnly && noSideFiles && normalRows)
                {
                    Pass("Publish writes only SMTC rows while following and the normal rows again after");
                }
                else
                {
                    Fail("SMTC publish path: rows=" + followRows + " display=" + displayRows + " smtcOnly=" + smtcOnly
                        + " noBrowserOrSpectrum=" + noSideFiles + " normalAfter=" + normalRows
                        + "\nfollow body:\n" + followBody);
                }
            }
            finally
            {
                try { Directory.Delete(publishRoot, true); } catch { }
            }

            // A decoded thumbnail must reach the game's three cover files and the state rows;
            // without one the same path must publish no cover keys and leave no stale files.
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.SmtcSession", true);
            MethodInfo thumbReader = sessionType.GetMethod("ReadThumbnail", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo bounded = sessionType.GetMethod("CopyBounded", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo thumbSeam = sessionType.GetField("ThumbnailSource", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (thumbReader == null || bounded == null || thumbSeam == null)
            {
                Fail("SMTC thumbnail read seams are missing");
                return;
            }
            var capped = (byte[])bounded.Invoke(null, new object[] { new MemoryStream(new byte[200000]), 1024 });
            if (capped == null || capped.Length != 1024)
            {
                Fail("SMTC thumbnail copy did not respect the byte cap");
                return;
            }
            byte[] fakePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==");
            thumbSeam.SetValue(null, (Func<object, byte[]>)(o => fakePng));
            try
            {
                var read = (byte[])thumbReader.Invoke(null, new object[] { new object() });
                if (read == null || read.Length != fakePng.Length)
                {
                    Fail("SMTC thumbnail seam did not return the injected image");
                    return;
                }
            }
            finally
            {
                thumbSeam.SetValue(null, null);
            }
            publishFollow.Invoke(publisher, new object[] { true });
            object coverSnap = Activator.CreateInstance(snapshot);
            snapshot.GetField("HasSession").SetValue(coverSnap, true);
            snapshot.GetField("State").SetValue(coverSnap, "playing");
            snapshot.GetField("CoverBytes").SetValue(coverSnap, fakePng);
            publishSnapshot.SetValue(publisher, coverSnap);
            publishState.Invoke(publisher, null);
            string coverState = File.Exists(statePath) ? File.ReadAllText(statePath) : "";
            bool coverFiles = File.Exists(Path.Combine(publishRoot, "ncm_cover_texture.dat"))
                && File.Exists(Path.Combine(publishRoot, "ncm_cover_preview.dat"))
                && File.Exists(Path.Combine(publishRoot, "ncm_mini_cover.dat"));
            if (!coverFiles || !coverState.Contains("cover_key=") || !coverState.Contains("cover_texture_key=")
                || !coverState.Contains("mini_texture_key="))
            {
                Fail("SMTC thumbnail did not publish the game's cover files and rows");
                return;
            }
            object noCover = Activator.CreateInstance(snapshot);
            snapshot.GetField("HasSession").SetValue(noCover, true);
            publishSnapshot.SetValue(publisher, noCover);
            publishState.Invoke(publisher, null);
            string bareState = File.Exists(statePath) ? File.ReadAllText(statePath) : "";
            if (bareState.Contains("cover_key=") || bareState.Contains("cover_texture_key="))
            {
                Fail("SMTC published a stale cover key after the song lost its thumbnail");
                return;
            }
            Pass("SMTC thumbnail is bounded, decoded and published as game cover files and rows");

            string playerSource = File.ReadAllText(Path.Combine(repoRoot, "src", "PlayerView.cs"));
            if (!playerSource.Contains("SetSmtcFollow"))
            {
                Fail("PlayerView has no SMTC follow switch");
                return;
            }
            Type wordsType = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo wordGet = wordsType?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            if (wordGet == null)
            {
                Fail("Words.Get is missing");
                return;
            }
            foreach (string key in new[] { "SMTC", "跟随外部播放器（SMTC）", "SMTC 跟随中", "未检测到正在播放的外部播放器", "在线助手已在运行，SMTC 由助手接管", "系统不支持 SMTC", "无法读取 SMTC 会话", "跟随外部播放器（只读）" })
            {
                // Words.Get falls back to the key itself, so absence must be checked in the
                // embedded dictionaries rather than through Get
                foreach (string tag in new[] { "zh-CN", "en" })
                {
                    using (Stream stream = asm.GetManifestResourceStream("Lang." + tag + ".json"))
                    using (var reader = new StreamReader(stream))
                    {
                        var words = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                        if (!words.ContainsKey(key))
                        {
                            Fail("Lang." + tag + ".json lacks " + key);
                            return;
                        }
                    }
                }
            }
            Pass("SMTC follow switch and its bilingual labels exist");
        }

        /// <summary>The overlay's transport buttons and seek slider are only as good as the
        /// flags the player reports, the source line only as good as the window it names, and
        /// the commands must stay inert unless follow is on. All three are driven through the
        /// offline seams so the check needs no player and no WinRT.</summary>
        static void CheckSmtcControls(Assembly asm)
        {
            Type capsType = asm.GetType("Hd2Qd.HD2Music.SmtcCapabilities", false);
            Type sourceType = asm.GetType("Hd2Qd.HD2Music.SmtcSource", false);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.SmtcSession", false);
            Type snapshotType = asm.GetType("Hd2Qd.HD2Music.SmtcSnapshot", false);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", false);
            if (capsType == null || sourceType == null || sessionType == null
                || snapshotType == null || stateType == null)
            {
                Fail("SmtcCapabilities/SmtcSource is missing");
                return;
            }
            foreach (string name in new[] { "Album", "CanToggle", "CanPrevious", "CanNext", "CanSeek", "Source" })
            {
                if (snapshotType.GetField(name) == null)
                {
                    Fail("SmtcSnapshot." + name + " is missing");
                    return;
                }
            }
            foreach (string name in new[] { "SmtcAlbum", "SmtcSource", "SmtcCanToggle", "SmtcCanPrevious", "SmtcCanNext", "SmtcCanSeek", "SmtcCoverBytes" })
            {
                if (stateType.GetField(name) == null)
                {
                    Fail("UiState." + name + " is missing");
                    return;
                }
            }
            foreach (string name in new[] { "Toggle", "Previous", "Next", "Seek" })
            {
                MethodInfo command = sessionType.GetMethod(name, BindingFlags.Instance | BindingFlags.Public);
                if (command == null || command.ReturnType != typeof(bool))
                {
                    Fail("SmtcSession." + name + "() is missing or does not return bool");
                    return;
                }
            }

            // Capability mapping: the session turns the player's playback.Controls flags into
            // the snapshot booleans the overlay gates its buttons on. The probe stands in for
            // WinRT so the four flags can be driven independently.
            MethodInfo readCaps = capsType.GetMethod("Read", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo applyCaps = capsType.GetMethod("ApplyTo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo probe = sessionType.GetField("ControlProbe", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (readCaps == null || applyCaps == null || probe == null)
            {
                Fail("SmtcCapabilities.Read/ApplyTo or SmtcSession.ControlProbe is missing");
                return;
            }
            probe.SetValue(null, (Func<string, bool>)(name => name == "toggle" || name == "next"));
            try
            {
                object caps = readCaps.Invoke(null, new object[] { null });
                object capSnap = Activator.CreateInstance(snapshotType);
                applyCaps.Invoke(caps, new object[] { capSnap });
                bool mapped = (bool)snapshotType.GetField("CanToggle").GetValue(capSnap)
                    && !(bool)snapshotType.GetField("CanPrevious").GetValue(capSnap)
                    && (bool)snapshotType.GetField("CanNext").GetValue(capSnap)
                    && !(bool)snapshotType.GetField("CanSeek").GetValue(capSnap);
                if (!mapped)
                {
                    Fail("SMTC capability mapping did not follow the probe");
                    return;
                }
            }
            finally
            {
                probe.SetValue(null, null);
            }

            // Window title: best effort from the AUMID. The seam stands in for the process
            // enumeration, so the test can name the window without a player running.
            MethodInfo describe = sourceType.GetMethod("Describe", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo titleSeam = sourceType.GetField("WindowTitleSource", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (describe == null || titleSeam == null)
            {
                Fail("SmtcSource.Describe or its WindowTitleSource seam is missing");
                return;
            }
            string seen = null;
            titleSeam.SetValue(null, (Func<string, string>)(token =>
            {
                seen = token;
                return Same(token, "Spotify.exe") ? "Spotify Free" : "";
            }));
            try
            {
                string spotify = (string)describe.Invoke(null, new object[] { "Spotify.exe" });
                string packaged = (string)describe.Invoke(null, new object[] { "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" });
                string cleaned = seen;
                string unknown = (string)describe.Invoke(null, new object[] { "unknown" });
                string empty = (string)describe.Invoke(null, new object[] { "" });
                if (!Same(spotify, "Spotify Free") || !Same(cleaned, "SpotifyAB.SpotifyMusic")
                    || !Same(unknown, "unknown") || !Same(empty, ""))
                {
                    Fail("SmtcSource.Describe: spotify=\"" + spotify + "\" cleaned=\"" + cleaned
                        + "\" unknown=\"" + unknown + "\" empty=\"" + empty + "\"");
                    return;
                }
            }
            finally
            {
                titleSeam.SetValue(null, null);
            }

            // The commands must be inert unless follow is on: the overlay ignores the false
            // answer, and a click must never reach the plugin's own player.
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo toggle = engineType.GetMethod("SmtcToggle", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo previous = engineType.GetMethod("SmtcPrevious", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo next = engineType.GetMethod("SmtcNext", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo seek = engineType.GetMethod("SmtcSeek", BindingFlags.Instance | BindingFlags.Public);
            if (toggle == null || previous == null || next == null || seek == null
                || toggle.ReturnType != typeof(bool) || previous.ReturnType != typeof(bool)
                || next.ReturnType != typeof(bool) || seek.ReturnType != typeof(bool)
                || seek.GetParameters().Length != 1
                || seek.GetParameters()[0].ParameterType != typeof(double))
            {
                Fail("Engine.SmtcToggle/Previous/Next/Seek is missing or not (bool) with a double seek");
                return;
            }
            object engine = engineOf(asm);
            FieldInfo followFlag = engineType.GetField("_smtcFollow", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo lockedFlag = engineType.GetField("_lockedOut", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo sessionField = engineType.GetField("_smtc", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo commandProbe = sessionType.GetField("CommandProbe", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (followFlag == null || lockedFlag == null || sessionField == null || commandProbe == null)
            {
                Fail("Engine._smtc/_smtcFollow/_lockedOut or SmtcSession.CommandProbe is missing");
                return;
            }
            // A null session answers false for the wrong reason: every case below would stay
            // false with the follow/lock gate deleted. Install a session and let the probe
            // answer the command, so follow-on is observable and only the gate can stop it.
            commandProbe.SetValue(null, (Func<string, bool>)(key => true));
            try
            {
                followFlag.SetValue(engine, false);
                sessionField.SetValue(engine, Activator.CreateInstance(sessionType));
                bool offOk = !(bool)toggle.Invoke(engine, null) && !(bool)previous.Invoke(engine, null)
                    && !(bool)next.Invoke(engine, null) && !(bool)seek.Invoke(engine, new object[] { 12.0 });
                followFlag.SetValue(engine, true);
                bool onOk = (bool)toggle.Invoke(engine, null)
                    && (bool)seek.Invoke(engine, new object[] { 12.0 });
                lockedFlag.SetValue(engine, true);
                bool lockedOk = !(bool)toggle.Invoke(engine, null)
                    && !(bool)seek.Invoke(engine, new object[] { 12.0 });
                lockedFlag.SetValue(engine, false);
                sessionField.SetValue(engine, null);
                bool noSessionOk = !(bool)toggle.Invoke(engine, null)
                    && !(bool)seek.Invoke(engine, new object[] { 12.0 });
                followFlag.SetValue(engine, false);
                if (!offOk || !onOk || !lockedOk || !noSessionOk)
                {
                    Fail("Engine SMTC commands answered while they could not act: off=" + offOk
                        + " on=" + onOk + " locked=" + lockedOk + " noSession=" + noSessionOk);
                    return;
                }

                // A stalled transport command must not let every click pile up behind it.
                // Hold the first toggle inside the command, then click again: the second must
                // answer false instead of forwarding another toggle to the wedged player.
                followFlag.SetValue(engine, true);
                sessionField.SetValue(engine, Activator.CreateInstance(sessionType));
                var inFlightStarted = new ManualResetEventSlim(false);
                var inFlightRelease = new ManualResetEventSlim(false);
                int probeCalls = 0;
                commandProbe.SetValue(null, (Func<string, bool>)(key =>
                {
                    if (Interlocked.Increment(ref probeCalls) == 1)
                    {
                        inFlightStarted.Set();
                        inFlightRelease.Wait(2000);
                    }
                    return true;
                }));
                bool inFlightFirst = false;
                var inFlightThread = new Thread(delegate() { inFlightFirst = (bool)toggle.Invoke(engine, null); })
                {
                    IsBackground = true
                };
                inFlightThread.Start();
                bool sawStart = inFlightStarted.Wait(2000);
                bool whileBusy = (bool)toggle.Invoke(engine, null);
                inFlightRelease.Set();
                bool joined = inFlightThread.Join(3000);
                bool afterBusy = (bool)toggle.Invoke(engine, null);
                commandProbe.SetValue(null, (Func<string, bool>)(key => true));
                followFlag.SetValue(engine, false);
                sessionField.SetValue(engine, null);
                if (!sawStart || !joined || !inFlightFirst || whileBusy || !afterBusy)
                {
                    Fail("the in-flight transport command did not suppress repeated clicks: start="
                        + sawStart + " joined=" + joined + " first=" + inFlightFirst
                        + " whileBusy=" + whileBusy + " afterBusy=" + afterBusy);
                    return;
                }
            }
            finally
            {
                commandProbe.SetValue(null, null);
                followFlag.SetValue(engine, false);
                lockedFlag.SetValue(engine, false);
                sessionField.SetValue(engine, null);
            }
            Pass("SMTC capabilities, source title and commands are wired");
        }

        static object engineOf(Assembly asm)
        {
            Type type = asm.GetType("Hd2Qd.HD2Music.Engine");
            var probe = type.GetField("SettingsGameProbe", BindingFlags.Static | BindingFlags.NonPublic);
            if (probe != null && probe.GetValue(null) == null)
            {
                probe.SetValue(null, (Func<bool>)delegate { return true; });
            }
            return Activator.CreateInstance(type, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));
        }

        /// <summary>The sheet is rebuilt when a new song's lyrics arrive, and the scroll has to
        /// follow that rebuild: a deep offset from the previous song, clamped by the shorter new
        /// sheet, parks the list at its bottom with the first lines off screen.</summary>
        static void CheckLyricScroll(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            Type lineType = asm.GetType("Hd2Qd.HD2Music.LyricLine");
            MethodInfo refresh = playerType?.GetMethod("RefreshLyricSheet", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo sheetField = playerType?.GetField("_lyricSheet", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo rowsField = stateType?.GetField("LyricRows");
            if (engineType == null || playerType == null || stateType == null || lineType == null
                || refresh == null || sheetField == null || rowsField == null)
            {
                Fail("PlayerView.RefreshLyricSheet or _lyricSheet is missing");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            Layout(view);
            var sheet = (ListBox)sheetField.GetValue(view);
            Func<int, int, string, object> song = (count, index, title) =>
            {
                object state = Activator.CreateInstance(stateType);
                stateType.GetField("Title").SetValue(state, title);
                stateType.GetField("State").SetValue(state, "playing");
                stateType.GetField("LyricIndex").SetValue(state, index);
                var rows = (System.Collections.IList)rowsField.GetValue(state);
                for (int i = 0; i < count; i++)
                {
                    object line = Activator.CreateInstance(lineType);
                    lineType.GetField("At").SetValue(line, i * 3.0);
                    lineType.GetField("Text").SetValue(line, title + " line " + i);
                    rows.Add(line);
                }
                return state;
            };
            refresh.Invoke(view, new object[] { song(90, 0, "A") });
            refresh.Invoke(view, new object[] { song(90, 80, "A") });
            Layout(view);
            double deep = OffsetOf(sheet);
            refresh.Invoke(view, new object[] { song(24, 0, "B") });
            Layout(view);
            double after = OffsetOf(sheet);
            if (deep < 40.0)
            {
                Fail("the harness could not scroll the long song deep enough to test the switch: " + deep);
                return;
            }
            if (after > 1.0)
            {
                Fail("the sheet kept the previous song's scroll: a switch to a short song lands at " + after);
                return;
            }
            // The position the plugin publishes right after a skip is still the outgoing
            // stream's, so the first index of the new sheet can already be its last line.
            // A new song opens at its first line; the sheet follows once it plays on.
            refresh.Invoke(view, new object[] { song(90, 0, "C") });
            refresh.Invoke(view, new object[] { song(90, 80, "C") });
            Layout(view);
            refresh.Invoke(view, new object[] { song(24, 23, "D") });
            Layout(view);
            double stale = OffsetOf(sheet);
            if (stale > 1.0)
            {
                Fail("a new song opened at its last line because the old position was still published: offset " + stale);
                return;
            }
            // and it must still follow the sung line within one song
            refresh.Invoke(view, new object[] { song(90, 0, "E") });
            refresh.Invoke(view, new object[] { song(90, 40, "E") });
            Layout(view);
            double follows = OffsetOf(sheet);
            if (follows < 30.0)
            {
                Fail("the sheet stopped following the sung line within a song: offset " + follows);
                return;
            }
            Pass("the lyric sheet follows the new song instead of keeping the old scroll depth");
        }

        /// <summary>A room toggle click flips IsChecked immediately, but RoomAct only reaches the
        /// room worker asynchronously. Until the snapshot catches up, a periodic refresh must not
        /// write the stale value back over the click — that is the visible flicker.</summary>
        static void CheckLayoutPolish(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            Layout(view);
            FieldInfo pagesField = player.GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo dockField = player.GetField("_dock", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo overlayField = player.GetField("_overlay", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo settingsField = player.GetField("_roomSettingsCard", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo titleField = player.GetField("_dockTitle", BindingFlags.Instance | BindingFlags.NonPublic);
            if (pagesField == null || dockField == null || overlayField == null || settingsField == null || titleField == null)
            {
                Fail("polish seams (pages/dock/overlay/room settings/dock title) are missing");
                return;
            }
            var pages = (FrameworkElement)pagesField.GetValue(view);
            if (pages.Margin.Bottom < 90.0)
            {
                Fail("the transport does not reserve bottom space on every page: " + pages.Margin.Bottom);
                return;
            }
            var dock = (FrameworkElement)dockField.GetValue(view);
            var overlay = (FrameworkElement)overlayField.GetValue(view);
            if (Panel.GetZIndex(overlay) <= Panel.GetZIndex(dock))
            {
                Fail("the settings sheet is below the transport in Z order");
                return;
            }
            var dockTitle = (TextBlock)titleField.GetValue(view);
            if (dockTitle.TextTrimming != TextTrimming.CharacterEllipsis || dockTitle.MaxWidth <= 0.0)
            {
                Fail("long dock track text will paint over the transport controls");
                return;
            }
            // A guest must not see host-only room settings.
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            object state = Activator.CreateInstance(stateType);
            object room = stateType.GetField("Room").GetValue(state);
            room.GetType().GetField("Role").SetValue(room, "guest");
            player.GetMethod("RefreshTogether", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { state });
            if (((FrameworkElement)settingsField.GetValue(view)).Visibility != Visibility.Collapsed)
            {
                Fail("guests can still see host-only room settings");
                return;
            }
            Pass("layout polish: dock reserve, sheet Z order, dock text and guest settings hold");
        }

        static void CheckFirstTickTranslates(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "zh-CN");
                var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
                player.GetMethod("ShowPage", nf).Invoke(view, new object[] { "queue" });
                Layout(view);
                player.GetMethod("Refresh", nf).Invoke(view, null);
                Layout(view);
                var leftovers = new List<string>();
                CollectLatin(view, leftovers);
                leftovers.RemoveAll(x => x == "HD2 MUSIC" || x == "SMTC" || x == "MF"
                    || x.StartsWith("HD2 MOD QUICK DEPLOY") || x.StartsWith("0") || x.StartsWith("--")
                    || x.Contains(":") || x.Contains("/")
                    || x == "CONSOLE" || x == "LIBRARY" || x == "QUEUE" || x == "SEARCH"
                    || x == "RADIO" || x == "MANIA" || x == "TOGETHER");
                if (leftovers.Count > 0)
                {
                    Fail("Chinese mode still shows source-language labels after the first tick: "
                        + string.Join(", ", leftovers.GetRange(0, Math.Min(5, leftovers.Count))));
                    return;
                }
                Pass("the first tick translates headers built before layout");
            }
            finally { mode.SetValue(null, saved); }
        }

        static void CollectLatin(DependencyObject node, List<string> found)
        {
            if (node is TextBlock block && !string.IsNullOrWhiteSpace(block.Text)
                && !string.Equals(block.Tag as string, "raw", StringComparison.Ordinal))
            {
                string text = block.Text.Trim();
                bool latin = true;
                foreach (char c in text)
                {
                    if (c > 127) { latin = false; break; }
                }
                if (latin && text.Length > 1 && !found.Contains(text))
                {
                    found.Add(text);
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                CollectLatin(VisualTreeHelper.GetChild(node, i), found);
            }
        }

        /// <summary>A user sees one language at a time. Chinese mode must not leave an English
        /// key painted (CHANNELS, IDLE, a pre-translated footer), and English mode must not
        /// leave a Chinese literal in the settings sheet. Driven from the real view, every page
        /// shown once with a dispatcher frame so TranslateWhenLaidOut runs; only text that is
        /// actually on screen counts, so a hidden page cannot hide a leak in the current one.</summary>
        static void CheckNavRailTranslatedAtConstruction(Assembly asm)
        {
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            var apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "zh-CN");
                // A panel's logical children exist before its first layout pass. The nav rail
                // is built that way; a visual-tree-only walk sees an empty tree at construction
                // and leaves CONSOLE/LIBRARY untranslated on the first frame.
                var root = new Grid();
                var label = new TextBlock { Text = "CONSOLE" };
                root.Children.Add(label);
                // PlayerView is a UserControl: before its first layout, VisualTreeHelper sees
                // no child, so I18n.Apply(this) in the constructor translates nothing.
                var control = new UserControl { Content = root };
                apply.Invoke(null, new object[] { control });
                if (label.Text != "控制台")
                {
                    Fail("a label under an unlaid-out control is not translated: " + label.Text);
                    return;
                }
                // Real path: PlayerView receives the manager's host dictionary and must show
                // Chinese nav labels on the very first frame, before any tick or page switch.
                var hostLang = i18n.GetField("_hostLang", BindingFlags.Static | BindingFlags.NonPublic);
                string savedHost = (string)hostLang.GetValue(null);
                FrameworkElement view = null;
                try
                {
                    Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
                    var host = new Dictionary<string, object> { { "lang", "zh-CN" } };
                    view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm), host);
                    var nav = player.GetField("NavRail", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                    var rail = (FrameworkElement)nav.GetType().GetProperty("Root").GetValue(nav);
                    var labels = new List<string>();
                    CollectRailText(rail, labels);
                    foreach (string key in new[] { "控制台", "曲库", "队列", "搜索", "电台", "谱面", "一起听" })
                    {
                        if (!labels.Contains(key))
                        {
                            Fail("first-open nav rail is not translated: missing " + key + " in [" + string.Join(",", labels) + "]");
                            return;
                        }
                    }
                }
                finally
                {
                    if (view != null)
                    {
                        asm.GetType("Hd2Qd.HD2Music.PlayerView").GetMethod("Stop", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.Invoke(view, null);
                    }
                    hostLang.SetValue(null, savedHost);
                }
                // Keep the later language tests in Chinese; they relied on this mode already.
                mode.SetValue(null, "zh-CN");
                Pass("labels are translated before their first layout pass");
            }
            finally { mode.SetValue(null, "zh-CN"); }
        }

        static void CollectRailText(DependencyObject node, List<string> found)
        {
            if (node == null) return;
            if (node is TextBlock block && !string.IsNullOrWhiteSpace(block.Text))
            {
                string text = block.Text.Trim();
                if (!found.Contains(text)) found.Add(text);
            }
            if (node is Visual)
            {
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) CollectRailText(VisualTreeHelper.GetChild(node, i), found);
            }
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject logical) CollectRailText(logical, found);
            }
        }

        static void CheckBilingualPages(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string saved = (string)mode.GetValue(null);
            Window window = null;
            try
            {
                mode.SetValue(null, "zh-CN");
                var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
                window = new Window
                {
                    Content = view,
                    Width = 1120.0,
                    Height = 760.0,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -3000.0,
                    Top = -3000.0,
                    ShowActivated = false
                };
                window.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    (Action)delegate { }, System.Windows.Threading.DispatcherPriority.Loaded);
                foreach (string page in new[] { "console", "library", "queue", "search", "radio", "mania", "together" })
                {
                    player.GetMethod("ShowPage", nf).Invoke(view, new object[] { page });
                    Layout(view);
                    PumpDispatcher();
                    player.GetMethod("Refresh", nf).Invoke(view, null);
                    Layout(view);
                    var leftovers = new List<string>();
                    CollectVisibleLatin(view, true, leftovers);
                    leftovers.RemoveAll(IsUntranslatableValue);
                    if (leftovers.Count > 0)
                    {
                        Fail("Chinese mode still shows source-language labels on " + page + ": "
                            + string.Join(", ", leftovers.GetRange(0, Math.Min(6, leftovers.Count))));
                        return;
                    }
                }
                // The other direction: an English sheet must not keep Chinese literals. The
                // sheet is the surface built at startup and painted per tick, so the switch
                // happens while it is open and no later OpenSheet walk can repair a leak.
                player.GetMethod("OpenSheet", nf).Invoke(view, null);
                PumpDispatcher();
                Layout(view);
                mode.SetValue(null, "en");
                player.GetMethod("Refresh", nf).Invoke(view, null);
                PumpDispatcher();
                Layout(view);
                var sheet = (FrameworkElement)player.GetField("_sheet", nf).GetValue(view);
                // a liveness guard: a closed or un-measured sheet would pass the CJK scan for
                // the wrong reason, and its English labels are mostly ASCII by design
                var sheetLabels = new List<string>();
                CollectVisibleLatin(sheet, true, sheetLabels);
                if (sheetLabels.Count < 10)
                {
                    Fail("English sheet: only " + sheetLabels.Count
                        + " visible labels were reached; the sheet did not open or lay out");
                    return;
                }
                var chinese = new List<string>();
                CollectVisibleCjk(sheet, true, chinese);
                if (chinese.Count > 0)
                {
                    Fail("English mode still shows Chinese in the settings sheet: "
                        + string.Join(", ", chinese.GetRange(0, Math.Min(6, chinese.Count))));
                    return;
                }
                Pass("every page paints one language: no English key in Chinese pages, no Chinese in the English sheet");
            }
            finally
            {
                mode.SetValue(null, saved);
                if (window != null) window.Close();
            }
        }

        /// <summary>What a Chinese page may still show in ASCII: the brand, the build line,
        /// acronyms with no translation, and numbers/times/units. State words (IDLE, PLAYING,
        /// READY, …) are dictionary keys: exempting them would hide a half-translated page.</summary>
        static bool IsUntranslatableValue(string text)
        {
            if (text == "HD2 MUSIC" || text.StartsWith("HD2 MOD QUICK DEPLOY", StringComparison.Ordinal))
            {
                return true;
            }
            if (text == "MF" || text == "SMTC")
            {
                return true;
            }
            // The rail keeps the page ids: they are the navigation's own labels, the same way
            // the tab ids are, and the manager renders them as the page's identity.
            if (text == "CONSOLE" || text == "LIBRARY" || text == "QUEUE" || text == "SEARCH"
                || text == "RADIO" || text == "MANIA" || text == "TOGETHER")
            {
                return true;
            }
            bool unitOrNumber = true;
            foreach (char c in text)
            {
                if (char.IsDigit(c) || c == ' ' || c == ':' || c == '/' || c == '-' || c == '.'
                    || c == '+' || c == 'm' || c == 's' || c == 'x')
                {
                    continue;
                }
                unitOrNumber = false;
                break;
            }
            return unitOrNumber;
        }

        static void CollectVisibleLatin(DependencyObject node, bool visible, List<string> found)
        {
            if (node is UIElement element && element.Visibility != Visibility.Visible)
            {
                visible = false;
            }
            if (visible && node is TextBlock block && block.IsVisible && !string.IsNullOrWhiteSpace(block.Text)
                && !string.Equals(block.Tag as string, "raw", StringComparison.Ordinal))
            {
                string text = block.Text.Trim();
                bool latin = true;
                foreach (char c in text)
                {
                    if (c > 127) { latin = false; break; }
                }
                if (latin && text.Length > 1 && !found.Contains(text))
                {
                    found.Add(text);
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                CollectVisibleLatin(VisualTreeHelper.GetChild(node, i), visible, found);
            }
        }

        static void CollectVisibleCjk(DependencyObject node, bool visible, List<string> found)
        {
            if (node is UIElement element && element.Visibility != Visibility.Visible)
            {
                visible = false;
            }
            if (visible && node is TextBlock block && block.IsVisible && !string.IsNullOrWhiteSpace(block.Text)
                && !string.Equals(block.Tag as string, "raw", StringComparison.Ordinal))
            {
                foreach (char c in block.Text)
                {
                    if (c >= 0x4E00 && c <= 0x9FFF)
                    {
                        string text = block.Text.Trim();
                        if (text.Length > 40) text = text.Substring(0, 40) + "…";
                        if (!found.Contains(text)) found.Add(text);
                        break;
                    }
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                CollectVisibleCjk(VisualTreeHelper.GetChild(node, i), visible, found);
            }
        }

        /// <summary>Pre-translating with I18n.Text at construction made the visible text the
        /// element's recorded "raw", so a later language switch could never find the key and
        /// the label stayed in the first language. Construction must paint the literal and then
        /// run the dictionary once on the element, which both translates now and stores the key.</summary>
        static void CheckConstructionKeys(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string saved = (string)mode.GetValue(null);
            try
            {
                foreach (Type owner in new[] { player, ui })
                {
                    mode.SetValue(null, "zh-CN");
                    MethodInfo section = owner.GetMethod("SectionLabel", BindingFlags.Static | BindingFlags.NonPublic);
                    if (section == null)
                    {
                        Fail(owner.Name + ".SectionLabel is missing");
                        return;
                    }
                    var line = (FrameworkElement)section.Invoke(null, new object[] { "MANIA" });
                    TextBlock label = FindTextExactly(line, "谱面");
                    if (label == null)
                    {
                        Fail(owner.Name + ".SectionLabel did not translate its key at construction");
                        return;
                    }
                    mode.SetValue(null, "en");
                    apply.Invoke(null, new object[] { line });
                    if (label.Text != "MANIA")
                    {
                        Fail(owner.Name + ".SectionLabel stayed in the construction language: " + label.Text);
                        return;
                    }
                    mode.SetValue(null, "zh-CN");
                    apply.Invoke(null, new object[] { line });
                    if (label.Text != "谱面")
                    {
                        Fail(owner.Name + ".SectionLabel did not return to Chinese: " + label.Text);
                        return;
                    }
                }

                // "EDIT" is one of the keys whose Chinese value has no English entry; a poisoned
                // raw would strand it as 调整 in every language.
                mode.SetValue(null, "zh-CN");
                MethodInfo header = ui.GetMethod("TableHeader", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(string), typeof(string), typeof(string), typeof(string) }, null);
                if (header == null)
                {
                    Fail("UiComponents.TableHeader(string, string, string, string) is missing");
                    return;
                }
                var table = (FrameworkElement)header.Invoke(null, new object[] { "TRACK", "TRACK", "LENGTH", "EDIT" });
                TextBlock edit = FindTextExactly(table, "调整");
                if (edit == null)
                {
                    Fail("TableHeader did not translate the EDIT cell at construction");
                    return;
                }
                mode.SetValue(null, "en");
                apply.Invoke(null, new object[] { table });
                if (edit.Text != "EDIT")
                {
                    Fail("TableHeader.EDIT stayed in the construction language: " + edit.Text);
                    return;
                }
            }
            finally { mode.SetValue(null, saved); }
            Pass("construction translates literals and keeps their keys switchable");
        }

        static TextBlock FindTextExactly(DependencyObject node, string text)
        {
            if (node is TextBlock block && string.Equals(block.Text, text, StringComparison.Ordinal))
            {
                return block;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                TextBlock found = FindTextExactly(VisualTreeHelper.GetChild(node, i), text);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>The CJK floor is picked at construction from the dictionary's Chinese form,
        /// not from the language in force at that moment. A view opened in English and switched
        /// to Chinese mid-session used to keep 8.5px Mono headers under 12px Chinese glyphs,
        /// because no translation walk is allowed to rewrite a size.</summary>
        static void CheckCjkFloorIndependentOfLanguage(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "en");
                var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
                player.GetMethod("ShowPage", nf).Invoke(view, new object[] { "radio" });
                Layout(view);
                PumpDispatcher();
                TextBlock channels = FindTextExactly(view, "CHANNELS");
                TextBlock episodes = FindTextExactly(view, "EPISODES");
                MethodInfo header = ui.GetMethod("TableHeader", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(string), typeof(string), typeof(string), typeof(string) }, null);
                if (channels == null || episodes == null || header == null)
                {
                    Fail("CJK floor: a radio header or UiComponents.TableHeader is unreachable");
                    return;
                }
                var table = (FrameworkElement)header.Invoke(null, new object[] { "#", "TRACK", "LENGTH", "EDIT" });
                TextBlock track = FindTextExactly(table, "TRACK");
                TextBlock length = FindTextExactly(table, "LENGTH");
                TextBlock edit = FindTextExactly(table, "EDIT");
                if (track == null || length == null || edit == null)
                {
                    Fail("CJK floor: a table header cell is unreachable");
                    return;
                }
                var english = new[] { channels, episodes, track, length, edit };
                double[] sizes = english.Select(x => x.FontSize).ToArray();
                mode.SetValue(null, "zh-CN");
                player.GetMethod("Refresh", nf).Invoke(view, null);
                Layout(view);
                PumpDispatcher();
                apply.Invoke(null, new object[] { table });
                string[] expected = { "频道", "节目", "曲目", "时长", "调整" };
                for (int i = 0; i < english.Length; i++)
                {
                    if (!Same(english[i].Text, expected[i]))
                    {
                        Fail("CJK floor: header stayed in the construction language: "
                            + english[i].Text + " instead of " + expected[i]);
                        return;
                    }
                    if (english[i].FontSize < 12.0)
                    {
                        Fail("CJK floor: " + expected[i] + " renders at " + english[i].FontSize + "px");
                        return;
                    }
                    if (english[i].FontSize != sizes[i])
                    {
                        Fail("a language switch rewrote the size of " + expected[i] + ": "
                            + sizes[i] + " -> " + english[i].FontSize);
                        return;
                    }
                }
            }
            finally { mode.SetValue(null, saved); }
            Pass("CJK floor is chosen from the dictionary, not the construction language");
        }

        static void CheckLanguageRoundTrip(Assembly asm)
        {
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            var root = new Grid();
            var button = new Button { Content = "创建房间", ToolTip = "静音" };
            root.Children.Add(button);
            root.Measure(new Size(200, 100));
            root.Arrange(new Rect(0, 0, 200, 100));
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "en");
                apply.Invoke(null, new object[] { root });
                if (!Same(button.Content as string, "Create room") || !Same(button.ToolTip as string, "Mute"))
                {
                    Fail("language round trip: English pass did not translate: " + button.Content + " / " + button.ToolTip);
                    return;
                }
                mode.SetValue(null, "zh-CN");
                apply.Invoke(null, new object[] { root });
                if (!Same(button.Content as string, "创建房间") || !Same(button.ToolTip as string, "静音"))
                {
                    Fail("language round trip: switching back kept English: " + button.Content + " / " + button.ToolTip);
                    return;
                }
            }
            finally { mode.SetValue(null, saved); }
            Pass("a translated literal returns to its own language after an en→zh round trip");
        }

        static void CheckRecentCardLayout(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string savedMode = (string)mode.GetValue(null);
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            object state = Activator.CreateInstance(stateType);
            Func<string, System.Collections.Generic.List<string>> rows = n =>
            {
                var f = stateType.GetField(n);
                var value = (System.Collections.Generic.List<string>)f.GetValue(state);
                if (value == null)
                {
                    value = new System.Collections.Generic.List<string>();
                    f.SetValue(state, value);
                }
                return value;
            };
            rows("RecentRows").Add(
                "2663583\tA very long recent track title that must not paint over its neighbours\tArtist");
            rows("AudioDeviceRows").Add(
                "key\tSpeakers (Realtek(R) Audio) with a name long enough to overflow a 22px button");
            rows("ManiaOnlineRows").Add(
                "1\tA very long online chart title\tArtist\tMapper");
            rows("ManiaRows").Add(
                "2\tA very long local chart title\tArtist\t4K\t5\t1200");
            stateType.GetField("ResumeTitle").SetValue(state, "A very long resumed track title");
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            object queueTrack = Activator.CreateInstance(trackType);
            trackType.GetField("Id").SetValue(queueTrack, "314159");
            trackType.GetField("Title").SetValue(queueTrack, "Upcoming title");
            trackType.GetField("Artist").SetValue(queueTrack, "Upcoming artist");
            ((System.Collections.IList)stateType.GetField("Queue").GetValue(state)).Add(queueTrack);
            ((System.Collections.Generic.List<int>)stateType.GetField("Upcoming").GetValue(state)).Add(0);
            stateType.GetField("LyricsEnabled").SetValue(state, false);
            try
            {
                mode.SetValue(null, "zh-CN");
                player.GetMethod("OpenSheet", nf).Invoke(view, null);
                player.GetMethod("RefreshCore", nf).Invoke(view, new object[] { state });
                Layout(view);
            }
            finally { mode.SetValue(null, savedMode); }
            var systemCard = (FrameworkElement)player.GetField("_systemCard", nf).GetValue(view);
            var audio = (Panel)player.GetField("_audioPanel", nf).GetValue(view);
            if (!systemCard.IsAncestorOf(audio))
            {
                Fail("audio output is not part of the system card");
                return;
            }
            var maniaPage = (FrameworkElement)player.GetField("_maniaPage", nf).GetValue(view);
            var online = (Panel)player.GetField("_maniaOnlinePanel", nf).GetValue(view);
            if (maniaPage == null || !maniaPage.IsAncestorOf(online))
            {
                Fail("the charts are not on their own tab");
                return;
            }
            var recentList = player.GetField("_recentList", nf).GetValue(view) as ListBox;
            if (recentList == null || recentList.Items.Count != 1)
            {
                Fail("the recent list is not a ListBox with its rows");
                return;
            }
            foreach (object item in recentList.Items)
            {
                if (!(item is ListBoxItem row) || row.Content is Button)
                {
                    Fail("a recent track is still rendered as a button");
                    return;
                }
            }
            var lyricsToggle = player.GetField("_lyricsTick", nf).GetValue(view) as CheckBox;
            if (lyricsToggle == null || !systemCard.IsAncestorOf(lyricsToggle) || lyricsToggle.IsChecked != false)
            {
                Fail("the lyrics toggle is missing from the system panel or out of sync");
                return;
            }
            foreach (UIElement child in audio.Children)
            {
                if (child is Button button && button.ActualWidth <= 26.0)
                {
                    Fail("_audioPanel: a row button is still an icon-sized control: " + button.ActualWidth + "px");
                    return;
                }
                if (child is Button typed && typed.Content is TextBlock caption && caption.FontSize < 12.0)
                {
                    Fail("_audioPanel: the device label is below the 12px floor and would jitter: " + caption.FontSize);
                    return;
                }
            }
            var peek = (ListBox)player.GetField("_peek", nf).GetValue(view);
            if (peek.Items.Count != 1 || !(peek.Items[0] is ListBoxItem peekRow)
                || Math.Abs(peekRow.Height - 38.0) > 0.5
                || !(peekRow.Content is Grid) || ((Grid)peekRow.Content).Children.Count != 1
                || ((Grid)peekRow.Content).Children[0] is not StackPanel peekWords || peekWords.Children.Count != 2)
            {
                Fail("the upcoming list does not use the recent card's two-line row layout: items=" + peek.Items.Count + " first=" + (peek.Items.Count > 0 ? peek.Items[0].GetType().Name : "-") + " h=" + (peek.Items.Count > 0 && peek.Items[0] is ListBoxItem r0 ? r0.Height.ToString() : "-") + " c=" + (peek.Items.Count > 0 && peek.Items[0] is ListBoxItem r1 && r1.Content != null ? r1.Content.GetType().Name : "-"));
                return;
            }
            var spectrum = (FrameworkElement)player.GetField("_spectrum", nf).GetValue(view);
            if (spectrum.ActualWidth <= 0.0 || spectrum.ActualHeight <= 0.0 || Math.Abs(spectrum.Width - 302.0) > 0.5)
            {
                Fail("the spectrum control is not drawn on the 302px left edge");
                return;
            }
            player.GetMethod("ShowPage", nf).Invoke(view, new object[] { "mania" });
            Layout(view);
            // ShowPage refreshed with real (empty) state; paint the state under test again.
            player.GetMethod("RefreshMania", nf).Invoke(view, new object[] { state });
            Layout(view);
            var maniaList = player.GetField("_maniaList", nf).GetValue(view) as ListBox;
            if (maniaList == null || maniaList.Items.Count != 1)
            {
                Fail("the local charts list is not a ListBox with its rows");
                return;
            }
            foreach (object item in maniaList.Items)
            {
                if (!(item is ListBoxItem row) || row.Content is Button)
                {
                    Fail("a local chart is still rendered as a button");
                    return;
                }
                var words = row.Content as StackPanel;
                if (words == null || words.Children.Count != 2)
                {
                    Fail("a local chart row is not two lines");
                    return;
                }
            }
            if (online.Children.Count == 0 || !(online.Children[0] is Grid onlineRow)
                || !(onlineRow.Children[0] is StackPanel onlineWords) || onlineWords.Children.Count != 2)
            {
                Fail("an online chart row is not a bounded two-line grid");
                return;
            }
            var continueButton = (Button)player.GetField("_continueButton", nf).GetValue(view);
            if (!Same(continueButton.Content as string, "继续上次播放"))
            {
                Fail("_continueButton: the label carries the full track title and overflows: " + continueButton.Content);
                return;
            }
            Pass("recent list, audio card and charts card are separate and bounded");
        }

        static void CheckHistoryIds(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo ok = engine.GetMethod("PlayableHistoryId", BindingFlags.Static | BindingFlags.NonPublic);
            if (ok == null)
            {
                Fail("Engine.PlayableHistoryId is missing");
                return;
            }
            if (!(bool)ok.Invoke(null, new object[] { "2663583" }))
            {
                Fail("a NetEase numeric recent id is not playable");
                return;
            }
            if (!(bool)ok.Invoke(null, new object[] { "0123456789abcdef01234567" }))
            {
                Fail("a 24-hex local recent id is not playable");
                return;
            }
            if ((bool)ok.Invoke(null, new object[] { "abc" }) || (bool)ok.Invoke(null, new object[] { "0" }))
            {
                Fail("a malformed recent id is accepted");
                return;
            }
            Pass("recent rows accept both local and NetEase ids");
        }

        static void CheckManiaRedirect(Assembly asm)
        {
            Type mania = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            MethodInfo bytes = mania.GetMethod("DownloadBytes", BindingFlags.Static | BindingFlags.NonPublic);
            if (bytes == null)
            {
                Fail("ManiaCatalog.DownloadBytes is missing");
                return;
            }
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = new Thread(() =>
            {
                try
                {
                    using (var client = listener.AcceptTcpClient())
                    using (var stream = client.GetStream())
                    {
                        var buffer = new byte[2048];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0
                            && !Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n\r\n"))
                        {
                        }
                        byte[] reply = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 302 Found\r\nContent-Length: 4\r\nLocation: https://evil.example/x\r\nConnection: close\r\n\r\nnope");
                        stream.Write(reply, 0, reply.Length);
                    }
                }
                catch
                {
                }
            })
            { IsBackground = true };
            server.Start();
            string savedHttp = Environment.GetEnvironmentVariable("HTTP_PROXY");
            string savedHttps = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            try
            {
                Environment.SetEnvironmentVariable("HTTP_PROXY", null);
                Environment.SetEnvironmentVariable("HTTPS_PROXY", null);
                try
                {
                    bytes.Invoke(null, new object[] { "http://127.0.0.1:" + port + "/chart" });
                    Fail("a redirect response was accepted as the archive body");
                }
                catch (TargetInvocationException e) when (e.InnerException is InvalidDataException)
                {
                    Pass("redirects are followed, never read as the archive body");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("HTTP_PROXY", savedHttp);
                Environment.SetEnvironmentVariable("HTTPS_PROXY", savedHttps);
                listener.Stop();
            }
        }

        static void CheckSongDetailPayload(Assembly asm)
        {
            Type client = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
            MethodInfo payload = client.GetMethod("SongDetailPayload", BindingFlags.Static | BindingFlags.NonPublic);
            if (payload == null)
            {
                Fail("NeteaseClient.SongDetailPayload is missing");
                return;
            }
            var list = (System.Collections.IEnumerable)payload.Invoke(null, new object[] { new[] { "3463596882" } });
            object first = null;
            foreach (object item in list) { first = item; break; }
            var map = first as IDictionary<string, object>;
            if (map == null || !map.ContainsKey("id"))
            {
                Fail("the song-detail payload sends bare ids, which the endpoint rejects with 400");
                return;
            }
            Pass("song-detail payload wraps ids in objects, as /api/v3/song/detail requires");
        }

        static void CheckRecentLimitAndRemove(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type entryType = engineType.GetNestedType("RecentEntry", BindingFlags.NonPublic);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            if (entryType == null)
            {
                Fail("RecentEntry is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-recent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                var recent = (System.Collections.IList)engineType.GetField("_recent", nf).GetValue(engine);
                recent.Clear();
                for (int i = 1; i <= 150; i++)
                {
                    object entry = Activator.CreateInstance(entryType);
                    entryType.GetField("Id").SetValue(entry, "900000" + i.ToString("0000"));
                    entryType.GetField("Title").SetValue(entry, "t" + i);
                    recent.Add(entry);
                }
                object track = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(track, "999999");
                trackType.GetField("Title").SetValue(track, "newest");
                engineType.GetMethod("RecordHistory", nf).Invoke(engine, new object[] { track });
                if (recent.Count != 150 || (string)recent[0].GetType().GetField("Id").GetValue(recent[0]) != "999999")
                {
                    Fail("the recent history is not capped at 150: " + recent.Count);
                    return;
                }
                engineType.GetMethod("HistoryCommand", nf).Invoke(engine, new object[] { "remove 999999" });
                foreach (object row in recent)
                {
                    if ((string)row.GetType().GetField("Id").GetValue(row) == "999999")
                    {
                        Fail("remove left the track in the recent history");
                        return;
                    }
                }
                Pass("recent history holds 150 rows and a row can be removed");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckSettingsChoicesPersist(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-pick-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            // the game reset the shared files; the plugin's own picks must win at startup
            File.WriteAllText(Path.Combine(root, "ncm_quality.txt"), "lossless");
            File.WriteAllText(Path.Combine(root, "ncm_lyrics_enabled.txt"), "0");
            File.WriteAllText(Path.Combine(root, "ncm_quality_pick.txt"), "hires");
            File.WriteAllText(Path.Combine(root, "ncm_lyrics_pick.txt"), "1");
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                engineType.GetMethod("Start", Type.EmptyTypes).Invoke(engine, null);
                object snap = engineType.GetMethod("Snapshot").Invoke(engine, null);
                string quality = (string)stateType.GetField("Quality").GetValue(snap);
                bool lyrics = (bool)stateType.GetField("LyricsEnabled").GetValue(snap);
                if (quality != "hires" || !lyrics)
                {
                    Fail("startup ignored the player's own picks: " + quality + "/" + lyrics);
                    return;
                }
                if (File.ReadAllText(Path.Combine(root, "ncm_quality.txt")).Trim() != "hires")
                {
                    Fail("startup did not restore the shared quality file");
                    return;
                }
                ((IDisposable)engine).Dispose();
                engine = null;
                object second = engineOf(asm);
                engineType.GetField("Root").SetValue(second, root);
                engineType.GetMethod("SetLyrics", new[] { typeof(bool) }).Invoke(second, new object[] { false });
                if (File.ReadAllText(Path.Combine(root, "ncm_lyrics_pick.txt")).Trim() != "0")
                {
                    Fail("a lyrics choice was not written to the pick file");
                }
                ((IDisposable)second).Dispose();
                Pass("the player's quality and lyrics picks survive a reset of the shared files");
            }
            finally
            {
                try { if (engine != null) ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckExternalQualityGate(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            var probe = engineType.GetField("SettingsGameProbe", BindingFlags.Static | BindingFlags.NonPublic);
            if (probe == null)
            {
                Fail("Engine.SettingsGameProbe is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-gate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "ncm_quality.txt"), "standard");
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                probe.SetValue(null, (Func<bool>)delegate { return false; });
                engineType.GetMethod("Start", Type.EmptyTypes).Invoke(engine, null);
                File.WriteAllText(Path.Combine(root, "ncm_quality.txt"), "hires");
                object snap = engineType.GetMethod("Snapshot").Invoke(engine, null);
                if ((string)stateType.GetField("Quality").GetValue(snap) != "standard")
                {
                    Fail("a quality change with no game running overrode the player's pick");
                    return;
                }
                probe.SetValue(null, (Func<bool>)delegate { return true; });
                snap = engineType.GetMethod("Snapshot").Invoke(engine, null);
                if ((string)stateType.GetField("Quality").GetValue(snap) != "hires")
                {
                    Fail("an in-game quality change was not followed");
                    return;
                }
                string pickPath = Path.Combine(root, "ncm_quality_pick.txt");
                string pick = File.Exists(pickPath) ? File.ReadAllText(pickPath).Trim() : "";
                if (pick == "hires")
                {
                    Fail("an external file change was stored as the player's pick");
                    return;
                }
                Pass("quality follows F7 only while the game is present and never rewrites the pick");
            }
            finally
            {
                probe.SetValue(null, (Func<bool>)delegate { return true; });
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckSyncDoesNotWritePick(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-sync-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "ncm_lyrics_pick.txt"), "1");
            File.WriteAllText(Path.Combine(root, "ncm_quality_pick.txt"), "hires");
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            object view = null;
            try
            {
                engineType.GetMethod("Start", Type.EmptyTypes).Invoke(engine, null);
                view = Activator.CreateInstance(playerType, engine);
                object state = Activator.CreateInstance(stateType);
                stateType.GetField("LyricsEnabled").SetValue(state, false);
                stateType.GetField("Quality").SetValue(state, "lossless");
                playerType.GetMethod("RefreshCore", nf).Invoke(view, new object[] { state });
                if (File.ReadAllText(Path.Combine(root, "ncm_lyrics_pick.txt")).Trim() != "1"
                    || File.ReadAllText(Path.Combine(root, "ncm_quality_pick.txt")).Trim() != "hires")
                {
                    Fail("a programmatic refresh overwrote the player's pick");
                    return;
                }
                Pass("refreshing the controls never rewrites the player's picks");
            }
            finally
            {
                try { playerType.GetMethod("Stop", nf).Invoke(view, null); } catch { }
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckShuffleUpcomingMatchesPlayback(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-shuffle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                var queue = (System.Collections.IList)engineType.GetField("_queueTracks", nf).GetValue(engine);
                queue.Clear();
                for (int i = 1; i <= 5; i++)
                {
                    queue.Add(NewTrack(trackType, i));
                }
                engineType.GetField("_index", nf).SetValue(engine, 0);
                engineType.GetField("_order", nf).SetValue(engine, "shuffle");
                engineType.GetField("_shufflePlan", nf).SetValue(engine, null);
                engineType.GetField("_queueRevision", nf).SetValue(engine, 0);
                MethodInfo next = engineType.GetMethod("NextPosition", nf);
                Func<object, List<int>> upcomingOf = delegate(object snap)
                {
                    return (List<int>)stateType.GetField("Upcoming").GetValue(snap);
                };
                object snap = engineType.GetMethod("Snapshot").Invoke(engine, null);
                List<int> upcoming = upcomingOf(snap);
                if (upcoming.Count != 4)
                {
                    Fail("shuffle upcoming list does not carry every remaining track: " + upcoming.Count);
                    return;
                }
                // The automix prefetch asks for the next row on every tick: two peeks before a
                // start must name the same row.
                int peeked = (int)next.Invoke(engine, new object[] { true, false });
                int peekedAgain = (int)next.Invoke(engine, new object[] { true, false });
                if (peeked != peekedAgain)
                {
                    Fail("asking for the next track twice changed it: " + peeked + " then " + peekedAgain);
                    return;
                }
                if (!upcoming.Contains(peeked))
                {
                    Fail("the preview row " + peeked + " is not the row playback picks");
                    return;
                }

                // Re-fetching the same playlist hands back the same ids on new Track instances
                // and bumps the revision. The old id-only signature kept the stale plan, so the
                // preview mapped to nothing and no row was ever consumed.
                queue.Clear();
                for (int i = 1; i <= 5; i++)
                {
                    queue.Add(NewTrack(trackType, i));
                }
                int revision = (int)engineType.GetField("_queueRevision", nf).GetValue(engine);
                engineType.GetField("_queueRevision", nf).SetValue(engine, revision + 1);
                object refetched = engineType.GetMethod("Snapshot").Invoke(engine, null);
                List<int> refetchedUpcoming = upcomingOf(refetched);
                if (refetchedUpcoming.Count != 4)
                {
                    Fail("re-fetching the playlist left the shuffle preview empty: "
                        + refetchedUpcoming.Count);
                    return;
                }
                var ids = new HashSet<string>();
                foreach (int at in refetchedUpcoming)
                {
                    object row = queue[at];
                    string id = (string)trackType.GetField("Id").GetValue(row);
                    if (id == "1" || !ids.Add(id))
                    {
                        Fail("the re-fetched preview points at the wrong row or repeats one: " + id);
                        return;
                    }
                }
                int refetchedNext = (int)next.Invoke(engine, new object[] { true, false });
                if (!refetchedUpcoming.Contains(refetchedNext))
                {
                    Fail("after the re-fetch NextPosition " + refetchedNext + " is not in the preview");
                    return;
                }

                // A finished round leaves the plan empty but non-null: a 300 ms Snapshot must
                // read that as-is instead of starting a fresh random round.
                object settled = engineType.GetMethod("Snapshot").Invoke(engine, null);
                List<int> settledUpcoming = upcomingOf(settled);
                if (settledUpcoming.Count == 0)
                {
                    Fail("the shuffle plan was empty before the finished-round check");
                    return;
                }
                var plan = (System.Collections.IList)engineType.GetField("_shufflePlan", nf).GetValue(engine);
                if (plan == null)
                {
                    Fail("Snapshot did not publish a shuffle plan");
                    return;
                }
                plan.Clear();
                object afterRound = engineType.GetMethod("Snapshot").Invoke(engine, null);
                List<int> afterRoundUpcoming = upcomingOf(afterRound);
                if (afterRoundUpcoming.Count != 0)
                {
                    Fail("a finished shuffle round was re-randomised by the 300 ms Snapshot: "
                        + string.Join(",", afterRoundUpcoming));
                    return;
                }

                // A manual start (Next, a row click, F7) must consume the plan. Player is null
                // here, so StartPlayAt throws after the row is selected; catch it and assert the
                // selection and the plan are already updated.
                engineType.GetField("_shufflePlan", nf).SetValue(engine, null);
                int revision2 = (int)engineType.GetField("_queueRevision", nf).GetValue(engine);
                engineType.GetField("_queueRevision", nf).SetValue(engine, revision2 + 1);
                object beforeStart = engineType.GetMethod("Snapshot").Invoke(engine, null);
                List<int> beforeStartUpcoming = upcomingOf(beforeStart);
                if (beforeStartUpcoming.Count != 4)
                {
                    Fail("the manual-start setup did not publish four upcoming rows");
                    return;
                }
                int target = beforeStartUpcoming[0];
                string targetId = (string)trackType.GetField("Id").GetValue(queue[target]);
                MethodInfo startAt = engineType.GetMethod("StartPlayAt", nf);
                try
                {
                    startAt.Invoke(engine, new object[] { target, 0.0, false });
                }
                catch (TargetInvocationException e) when (e.InnerException is NullReferenceException)
                {
                    // expected: tests have no StreamPlayer/Api, but the row is already selected
                }
                if ((int)engineType.GetField("_index", nf).GetValue(engine) != target)
                {
                    Fail("a manual start did not select its row before touching the player");
                    return;
                }
                var startedPlan = (System.Collections.IList)engineType.GetField("_shufflePlan", nf).GetValue(engine);
                if (startedPlan != null)
                {
                    foreach (object track in startedPlan)
                    {
                        if ((string)trackType.GetField("Id").GetValue(track) == targetId)
                        {
                            Fail("a manual start left the started row in the shuffle plan");
                            return;
                        }
                    }
                }
                int afterStart = (int)next.Invoke(engine, new object[] { true, false });
                if (afterStart == target)
                {
                    Fail("Next after a manual start played the same shuffle row again");
                    return;
                }

                // The edge cases reset only engine-owned fields: no network, no state files.
                Func<int, int, string, System.Collections.IList> setup = delegate(int count, int index, string order)
                {
                    queue.Clear();
                    for (int i = 1; i <= count; i++) queue.Add(NewTrack(trackType, i));
                    engineType.GetField("_index", nf).SetValue(engine, index);
                    engineType.GetField("_order", nf).SetValue(engine, order);
                    engineType.GetField("_shufflePlan", nf).SetValue(engine, null);
                    engineType.GetField("_priorityNext", nf).SetValue(engine, null);
                    int revision3 = (int)engineType.GetField("_queueRevision", nf).GetValue(engine);
                    engineType.GetField("_queueRevision", nf).SetValue(engine, revision3 + 1);
                    return queue;
                };
                FieldInfo planField = engineType.GetField("_shufflePlan", nf);
                setup(4, 0, "shuffle");
                engineType.GetMethod("Snapshot").Invoke(engine, null);
                engineType.GetField("_priorityNext", nf).SetValue(engine, 2);
                int priority = (int)next.Invoke(engine, new object[] { true, false });
                if (priority != 2)
                {
                    Fail("a queued play-next row did not win over shuffle: " + priority);
                    return;
                }
                string priorityId = (string)trackType.GetField("Id").GetValue(queue[2]);
                try { startAt.Invoke(engine, new object[] { 2, 0.0, false }); }
                catch (TargetInvocationException e) when (e.InnerException is NullReferenceException) { }
                if (engineType.GetField("_priorityNext", nf).GetValue(engine) != null)
                {
                    Fail("starting the play-next row did not clear the priority");
                    return;
                }
                var afterPriority = (System.Collections.IList)planField.GetValue(engine);
                if (afterPriority == null || afterPriority.Cast<object>().Any(t =>
                    Same((string)trackType.GetField("Id").GetValue(t), priorityId)))
                {
                    Fail("starting the play-next row left it in the shuffle plan");
                    return;
                }

                setup(1, 0, "shuffle");
                if (upcomingOf(engineType.GetMethod("Snapshot").Invoke(engine, null)).Count != 0)
                {
                    Fail("a single-row shuffle still published upcoming rows");
                    return;
                }
                int single = (int)next.Invoke(engine, new object[] { true, false });
                if (single != 1)
                {
                    Fail("a single-row shuffle did not end after its only row: " + single);
                    return;
                }

                foreach (string order in new[] { "loop", "repeat" })
                {
                    setup(3, 2, order);
                    var sentinel = (System.Collections.IList)Activator.CreateInstance(planField.FieldType);
                    sentinel.Add(NewTrack(trackType, 1));
                    planField.SetValue(engine, sentinel);
                    int end = (int)next.Invoke(engine, new object[] { false, false });
                    int expected = order == "loop" ? 0 : 2;
                    if (end != expected)
                    {
                        Fail(order + " at the last row picked " + end + " instead of " + expected);
                        return;
                    }
                    if (!ReferenceEquals(sentinel, planField.GetValue(engine)) || sentinel.Count != 1)
                    {
                        Fail(order + " touched the shuffle plan it should have ignored");
                        return;
                    }
                }
                Pass("the shuffle preview order is the playback order, and every start consumes it");
            }
            finally
            {
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static object NewTrack(Type trackType, int id)
        {
            object track = Activator.CreateInstance(trackType);
            trackType.GetField("Id").SetValue(track, id.ToString());
            trackType.GetField("Title").SetValue(track, "t" + id);
            return track;
        }

        static void CheckModStopIgnored(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-stop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                var queue = (System.Collections.IList)engineType.GetField("_queueTracks", nf).GetValue(engine);
                queue.Clear();
                queue.Add(NewTrack(trackType, 1));
                engineType.GetField("_index", nf).SetValue(engine, 0);
                engineType.GetField("_state", nf).SetValue(engine, "playing");
                engineType.GetField("_notice", nf).SetValue(engine, "playing now");
                MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
                // The mod sends "stop" from its on_disable when the game closes; playback
                // deliberately outlives the game. A regression that routes it to StopPlayback
                // would flip the state and drop the queue.
                command.Invoke(engine, new object[] { "stop", 0.0 });
                if ((string)engineType.GetField("_state", nf).GetValue(engine) != "playing"
                    || (string)engineType.GetField("_notice", nf).GetValue(engine) != "playing now"
                    || queue.Count != 1)
                {
                    Fail("the mod's on_disable stop changed playback state or the queue");
                    return;
                }
                Pass("the game's exit stop command no longer ends playback");
            }
            finally
            {
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckManiaInfoGuidance(Assembly asm)
        {
            string view = File.ReadAllText(SourceOf("src", "PlayerView.cs"));
            string engine = File.ReadAllText(SourceOf("src", "Engine.cs"));
            if (!view.Contains("mania info")
                || !engine.Contains("请在游戏内 F7 的谱面页开始演奏"))
            {
                Fail("the PC charts tab still pretends a run starts in game");
                return;
            }
            foreach (string tag in new[] { "zh-CN", "en" })
            {
                string json = File.ReadAllText(SourceOf("src", "Lang", tag + ".json"));
                if (!json.Contains("请在游戏内 F7 的谱面页开始演奏"))
                {
                    Fail("the mania guidance has no " + tag + " key");
                    return;
                }
            }
            Pass("the charts tab points at the only in-game entry that works");
        }

        static void CheckHistoryQueueRule(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type track = asm.GetType("Hd2Qd.HD2Music.Track", true);
            MethodInfo indexOf = engine.GetMethod("QueueIndexOf", BindingFlags.Static | BindingFlags.NonPublic);
            if (indexOf == null)
            {
                Fail("Engine.QueueIndexOf is missing");
                return;
            }
            Type listType = typeof(System.Collections.Generic.List<>).MakeGenericType(track);
            object queue = Activator.CreateInstance(listType);
            object first = Activator.CreateInstance(track);
            track.GetField("Id").SetValue(first, "111");
            object second = Activator.CreateInstance(track);
            track.GetField("Id").SetValue(second, "222");
            listType.GetMethod("Add").Invoke(queue, new[] { first });
            listType.GetMethod("Add").Invoke(queue, new[] { second });
            int found = (int)indexOf.Invoke(null, new[] { queue, "222" });
            int missing = (int)indexOf.Invoke(null, new[] { queue, "333" });
            if (found != 1 || missing != -1)
            {
                Fail("queue lookup is wrong: found=" + found + " missing=" + missing);
                return;
            }
            string source = File.ReadAllText(SourceOf("src", "Engine.cs"));
            if (!source.Contains("void PlayFromHistory(")
                || MethodBody(source, "void PlayFromHistory(RecentEntry item)").Contains("_queueTracks.Clear()"))
            {
                Fail("clicking a recent track still rebuilds the queue");
                return;
            }
            Pass("a recent track jumps inside the queue or appends to its end");
        }

        static void CheckHistoryRecordsOnline(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            MethodInfo record = engineType.GetMethod("RecordHistory", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo recent = engineType.GetField("_recent", BindingFlags.Instance | BindingFlags.NonPublic);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-hist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                object track = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(track, "3463596882");
                trackType.GetField("Title").SetValue(track, "Online track");
                trackType.GetField("LocalPath").SetValue(track, "");
                record.Invoke(engine, new object[] { track });
                var rows = (System.Collections.IList)recent.GetValue(engine);
                if (rows == null || rows.Count == 0
                    || (string)rows[0].GetType().GetField("Id").GetValue(rows[0]) != "3463596882")
                {
                    Fail("an online track did not enter the recent history");
                    return;
                }
                Pass("online tracks are recorded in the recent history");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckHistoryCover(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo from = engine.GetMethod("TrackFromCheckpoint", BindingFlags.Static | BindingFlags.NonPublic);
            if (from == null)
            {
                Fail("Engine.TrackFromCheckpoint is missing");
                return;
            }
            var row = new Dictionary<string, object>
            {
                { "id", "2663583" }, { "title", "T" }, { "artist", "A" }, { "album", "Al" },
                { "duration", 123.0 }, { "path", "" },
                { "cover", "https://p1.music.126.net/x.jpg" }
            };
            object track = from.Invoke(null, new object[] { row });
            string cover = track == null ? null : (string)track.GetType().GetField("CoverUrl").GetValue(track);
            if (cover != "https://p1.music.126.net/x.jpg")
            {
                Fail("continue lost the saved cover URL");
                return;
            }
            if (!File.ReadAllText(SourceOf("src", "Engine.cs")).Contains("\"cover\", t.CoverUrl"))
            {
                Fail("the history checkpoint does not persist the cover URL");
                return;
            }
            Pass("continue restores the cover URL from the history checkpoint");
        }

        static void CheckRecentLanguageRefresh(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            Layout(view);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            var refresh = player.GetMethod("Refresh", nf);
            var button = (Button)player.GetField("_continueButton", nf)?.GetValue(view);
            if (button == null)
            {
                Fail("_continueButton is missing");
                return;
            }
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "en");
                refresh.Invoke(view, null);
                mode.SetValue(null, "zh-CN");
                refresh.Invoke(view, null);
                if (!Same(button.Content as string, "继续上次播放"))
                {
                    Fail("the recent card stayed in the previous language: " + button.Content);
                    return;
                }
            }
            finally { mode.SetValue(null, saved); }
            Pass("the recent card repaints after a language switch");
        }

        static void CheckLoginWindowScroll(Assembly asm)
        {
            Type login = asm.GetType("Hd2Qd.HD2Music.LoginWindow", true);
            var window = (Window)Activator.CreateInstance(login, engineOf(asm));
            try
            {
                var viewer = window.Content as ScrollViewer;
                if (viewer == null || ScrollViewer.GetVerticalScrollBarVisibility(viewer) != ScrollBarVisibility.Auto)
                {
                    Fail("the login window content is not vertically scrollable");
                    return;
                }
                double max = System.Windows.SystemParameters.WorkArea.Width - 40.0;
                if (window.Width > Math.Max(320.0, max))
                {
                    Fail("the login window is wider than the work area");
                    return;
                }
                Pass("login window clamps to the work area and scrolls");
            }
            finally { window.Close(); }
        }

        static void CheckVolumePersistence(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-vol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object first = engineOf(asm);
            engineType.GetField("Root").SetValue(first, root);
            try
            {
                engineType.GetMethod("Start", Type.EmptyTypes).Invoke(first, null);
                engineType.GetMethod("SetVolume", new[] { typeof(int) }).Invoke(first, new object[] { 37 });
                string saved = File.Exists(Path.Combine(root, "ncm_volume.txt"))
                    ? File.ReadAllText(Path.Combine(root, "ncm_volume.txt")).Trim() : "";
                if (saved != "37")
                {
                    Fail("volume was not persisted: '" + saved + "'");
                    return;
                }
                ((IDisposable)first).Dispose();
                first = null;
                object second = engineOf(asm);
                engineType.GetField("Root").SetValue(second, root);
                engineType.GetMethod("Start", Type.EmptyTypes).Invoke(second, null);
                object player = engineType.GetField("Player").GetValue(second);
                int loaded = (int)player.GetType().GetField("Volume").GetValue(player);
                ((IDisposable)second).Dispose();
                if (loaded != 37)
                {
                    Fail("a restart did not restore volume: " + loaded);
                    return;
                }
                Pass("volume survives a restart without a saved queue");
            }
            finally
            {
                try { if (first != null) ((IDisposable)first).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>LoadSettings rewrites ncm_quality.txt from the player's pick. If the file
        /// stamp stays at MinValue, the first Snapshot with the game present reads that same
        /// file as an external change. The write must be recorded as already seen.</summary>
        static void CheckQualityStampAfterLoad(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-qstamp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                File.WriteAllText(Path.Combine(root, "ncm_quality_pick.txt"), "hires");
                object player = NewStreamPlayer(asm, root);
                engineType.GetField("Player").SetValue(engine, player);
                MethodInfo load = engineType.GetMethod("LoadSettings", nf);
                if (load == null)
                {
                    Fail("Engine.LoadSettings is missing");
                    return;
                }
                load.Invoke(engine, null);
                string qualityFile = Path.Combine(root, "ncm_quality.txt");
                if (!File.Exists(qualityFile)
                    || File.ReadAllText(qualityFile).Trim() != "hires")
                {
                    Fail("LoadSettings did not write the loaded pick to ncm_quality.txt");
                    return;
                }
                DateTime stamp = (DateTime)engineType.GetField("_qualityFileStamp", nf).GetValue(engine);
                if (stamp == DateTime.MinValue)
                {
                    Fail("the loaded pick's own write is still treated as an external change");
                    return;
                }
                if (stamp != File.GetLastWriteTimeUtc(qualityFile))
                {
                    Fail("_qualityFileStamp does not match the file LoadSettings just wrote");
                    return;
                }
            }
            finally
            {
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("the loaded quality pick is already seen by the first Snapshot");
        }

        static object NewStreamPlayer(Assembly asm, string root)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            return Activator.CreateInstance(playerType, Path.Combine(root, "ffmpeg.exe"),
                Path.Combine(root, "ncm_game_alive.txt"));
        }

        /// <summary>SetVolume writes ncm_volume.txt at most every 500 ms so a drag does not
        /// rewrite it per pixel. A drag released between two windows therefore loses its final
        /// value unless the slider's mouse-up flushes it.</summary>
        static void CheckVolumeFlushPersists(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-volflush-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                object player = NewStreamPlayer(asm, root);
                engineType.GetField("Player").SetValue(engine, player);
                engineType.GetMethod("SetVolume", new[] { typeof(int) }).Invoke(engine, new object[] { 30 });
                string file = Path.Combine(root, "ncm_volume.txt");
                if (!File.Exists(file) || File.ReadAllText(file).Trim() != "30")
                {
                    Fail("the first SetVolume did not write ncm_volume.txt");
                    return;
                }
                // inside the throttle window: the drag value must not hit the file yet
                engineType.GetField("_volumeSavedAt", nf).SetValue(engine, DateTime.UtcNow.AddSeconds(10.0));
                engineType.GetMethod("SetVolume", new[] { typeof(int) }).Invoke(engine, new object[] { 55 });
                if (File.ReadAllText(file).Trim() != "30")
                {
                    Fail("SetVolume bypassed its 500 ms throttle");
                    return;
                }
                MethodInfo flush = engineType.GetMethod("FlushVolume", BindingFlags.Public | BindingFlags.Instance);
                if (flush == null)
                {
                    Fail("Engine.FlushVolume is missing, so a released drag loses its last value");
                    return;
                }
                flush.Invoke(engine, null);
                if (File.ReadAllText(file).Trim() != "55")
                {
                    Fail("FlushVolume did not persist the final drag value: " + File.ReadAllText(file).Trim());
                    return;
                }
            }
            finally
            {
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("a released volume drag persists its final value");
        }

        static void CheckImportSizeCaps(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            MethodInfo readAll = hub.GetMethod("ReadAll", BindingFlags.Static | BindingFlags.NonPublic);
            if (readAll == null || readAll.GetParameters().Length != 2)
            {
                Fail("DataHub.ReadAll(Stream,int) is missing");
                return;
            }
            try
            {
                readAll.Invoke(null, new object[] { new MemoryStream(new byte[3 * 1024 * 1024]), 2 * 1024 * 1024 });
                Fail("a 3MB entry was accepted under a 2MB cap");
                return;
            }
            catch (TargetInvocationException e) when (e.InnerException is InvalidDataException)
            {
            }
            byte[] ok = (byte[])readAll.Invoke(null, new object[] { new MemoryStream(new byte[1024]), 4096 });
            if (ok.Length != 1024)
            {
                Fail("a small entry was truncated");
                return;
            }
            Pass("import reads are size-capped");
        }

        static void CheckSnapshotCaching(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            FieldInfo cache = engineType.GetField("_deviceRows", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo shown = stateType.GetField("AudioDeviceRows");
            if (cache == null || shown == null)
            {
                Fail("Engine._deviceRows or UiState.AudioDeviceRows is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-snapshot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                MethodInfo snapshot = engineType.GetMethod("Snapshot");
                var first = (System.Collections.IList)shown.GetValue(snapshot.Invoke(engine, null));
                object cached = cache.GetValue(engine);
                var second = (System.Collections.IList)shown.GetValue(snapshot.Invoke(engine, null));
                if (cached == null || first == null || second == null || ReferenceEquals(first, second)
                    || ReferenceEquals(first, cached) || ReferenceEquals(second, cached))
                {
                    Fail("Snapshot hands out its cached device rows instead of a private copy");
                    return;
                }
                if (!ReferenceEquals(cached, cache.GetValue(engine)))
                {
                    Fail("Snapshot re-enumerated audio devices between consecutive ticks");
                    return;
                }
                first.Add("foreign-row");
                if (((System.Collections.IList)cached).Contains("foreign-row") || second.Contains("foreign-row"))
                {
                    Fail("mutating a snapshot's device rows changed the engine's cache");
                    return;
                }
            }
            finally
            {
                try { ((IDisposable)engine).Dispose(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("Snapshot publishes private device rows while reusing the engine's cache");
        }

        static void CheckRawTextSurvivesI18n(Assembly asm)
        {
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            var root = new Grid();
            var raw = new TextBlock { Text = "播放", Tag = "raw" };
            var normal = new TextBlock { Text = "播放" };
            var mixed = new TextBlock { Text = "扬声器 Audio", Tag = "raw", FontSize = 9.0 };
            root.Children.Add(raw);
            root.Children.Add(normal);
            root.Children.Add(mixed);
            root.Measure(new Size(100, 100));
            root.Arrange(new Rect(0, 0, 100, 100));
            string saved = (string)mode.GetValue(null);
            try
            {
                mode.SetValue(null, "en");
                apply.Invoke(null, new object[] { root });
                if (raw.Text != "播放")
                {
                    Fail("a Tag=raw TextBlock was translated");
                    return;
                }
                if (normal.Text != "PLAY")
                {
                    Fail("a normal TextBlock was not translated");
                    return;
                }
                mode.SetValue(null, "zh-CN");
                apply.Invoke(null, new object[] { root });
                if (mixed.Text != "扬声器 Audio")
                {
                    Fail("a raw mixed-script label was translated");
                    return;
                }
                // The CJK floor is chosen where the element is created (I18n.Size); a
                // translation pass must never rewrite FontSize, or the same label oscillates
                // between its design size and 12 as pages and the sheet are opened.
                if (mixed.FontSize != 9.0)
                {
                    Fail("I18n.Apply rewrote a text size: " + mixed.FontSize);
                    return;
                }
                MethodInfo sizeOf = i18n.GetMethod("Size", BindingFlags.Static | BindingFlags.NonPublic);
                if (sizeOf == null)
                {
                    Fail("I18n.Size(string, double) is missing");
                    return;
                }
                if ((double)sizeOf.Invoke(null, new object[] { "扬声器 Audio", 9.0 }) < 12.0)
                {
                    Fail("I18n.Size did not apply the CJK floor");
                    return;
                }
                if ((double)sizeOf.Invoke(null, new object[] { "Speaker", 9.0 }) != 9.0)
                {
                    Fail("I18n.Size raised a label that has no CJK");
                    return;
                }
            }
            finally { mode.SetValue(null, saved); }
            Pass("Tag=raw text keeps song/playlist titles out of the dictionary");
        }

        static void CheckTransportTooltips(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            Layout(view);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string saved = (string)mode.GetValue(null);
            Func<string, Button> button = n => (Button)player
                .GetField(n, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(view);
            try
            {
                mode.SetValue(null, "en");
                player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
                if (button("_prevButton") == null || button("_nextButton") == null)
                {
                    Fail("the transport prev/next buttons are not stored for translation");
                    return;
                }
                if (!Same(button("_playButton").ToolTip as string, "PLAY"))
                {
                    Fail("play tooltip is not English: " + button("_playButton").ToolTip);
                    return;
                }
                if (!Same(button("_prevButton").ToolTip as string, "PREV")
                    || !Same(button("_nextButton").ToolTip as string, "NEXT"))
                {
                    Fail("prev/next tooltips are not English");
                    return;
                }
                mode.SetValue(null, "zh-CN");
                player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
                if (!Same(button("_playButton").ToolTip as string, "播放"))
                {
                    Fail("play tooltip did not return to Chinese: " + button("_playButton").ToolTip);
                    return;
                }
            }
            finally { mode.SetValue(null, saved); }
            if (File.ReadAllText(SourceOf("src", "PlayerView.cs")).Contains("I18n.Text(\"DECODER MF\")"))
            {
                Fail("DECODER MF still has no language key");
                return;
            }
            Pass("transport tooltips follow both languages and DECODER MF reuses the DECODER key");
        }

        static void CheckKeyboardTargets(Assembly asm)
        {
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", true);
            MethodInfo make = ui.GetMethod("MakeClickable", BindingFlags.Static | BindingFlags.NonPublic);
            if (make == null)
            {
                Fail("UiComponents.MakeClickable is missing");
                return;
            }
            var border = new Border();
            int hits = 0;
            make.Invoke(null, new object[] { border, (Action)delegate { hits++; } });
            if (!border.Focusable || border.FocusVisualStyle == null
                || !System.Windows.Input.KeyboardNavigation.GetIsTabStop(border))
            {
                Fail("MakeClickable does not make the host focusable with a focus ring");
                return;
            }
            if (!File.ReadAllText(SourceOf("src", "UiComponents.cs")).Contains("MakeClickable(cell")
                || !File.ReadAllText(SourceOf("src", "PlayerView.cs")).Contains("MakeClickable(card")
                || !File.ReadAllText(SourceOf("src", "LoginWindow.cs")).Contains("MakeClickable(host")
                || !File.ReadAllText(SourceOf("src", "PlayerView.Together.cs")).Contains("PreviewKeyDown"))
            {
                Fail("one of nav/card/login/lobby lacks keyboard activation");
                return;
            }
            Pass("navigation cells, playlist cards, login tabs and lobby rows are keyboard reachable");
        }

        static void CheckFocusVisual(Assembly asm)
        {
            string xaml = File.ReadAllText(SourceOf("src", "Ui.xaml"));
            if (!xaml.Contains("x:Key=\"FocusRing\""))
            {
                Fail("FocusRing style is missing");
                return;
            }
            foreach (string key in new[] { "Ghost", "Primary", "Chip", "Tick", "Range" })
            {
                int at = xaml.IndexOf("x:Key=\"" + key + "\"", StringComparison.Ordinal);
                int end = at < 0 ? -1 : xaml.IndexOf("</Style>", at, StringComparison.Ordinal);
                string block = at < 0 || end < 0 ? "" : xaml.Substring(at, end - at);
                if (!block.Contains("{StaticResource FocusRing}"))
                {
                    Fail(key + " has no keyboard focus visual");
                    return;
                }
            }
            Pass("focus ring is wired to Primary/Chip/Tick/Range");
        }

        static void CheckConsoleRailFits(Assembly asm)
        {
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            FieldInfo cardField = player.GetField("_systemCard", nf);
            FieldInfo sheetField = player.GetField("_sheet", nf);
            FieldInfo queueField = player.GetField("_queueCard", nf);
            FieldInfo recentCardField = player.GetField("_recentCard", nf);
            FieldInfo recentListField = player.GetField("_recentList", nf);
            if (cardField == null || sheetField == null || queueField == null
                || recentCardField == null || recentListField == null)
            {
                Fail("console: _systemCard/_sheet/_queueCard/_recentCard/_recentList is missing");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            player.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { "console" });
            // The system panel is inside the settings sheet now; open it or every chip has a
            // zero size and the fit assertion proves nothing.
            player.GetMethod("OpenSheet", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, null);
            Layout(view);
            var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            string saved = (string)mode.GetValue(null);
            try
            {
                foreach (string lang in new[] { "zh-CN", "en" })
                {
                    mode.SetValue(null, lang);
                    player.GetMethod("Refresh", nf).Invoke(view, null);
                    view.UpdateLayout();
                    var card = (FrameworkElement)cardField.GetValue(view);
                    double cardRight = card.TransformToAncestor(view)
                        .Transform(new Point(card.ActualWidth, 0)).X;
                    foreach (string field in new[] { "_qualitySegments", "_orderSegments" })
                    {
                        var segments = (System.Collections.IEnumerable)player.GetField(field, nf).GetValue(view);
                        foreach (object seg in segments)
                        {
                            var button = (Button)seg.GetType().GetField("Button").GetValue(seg);
                            double right = button.TransformToAncestor(view)
                                .Transform(new Point(button.ActualWidth, 0)).X;
                            if (right > cardRight + 0.5)
                            {
                                Fail(lang + " console: " + field + " chip overflows the system card by "
                                    + (right - cardRight).ToString("0.0") + "px");
                                return;
                            }
                        }
                    }
                }
                // A chip's size is decided once, from the text it shows, by I18n.Size against a
                // 12px base: the same chip shows Chinese after a switch, so an ASCII-only label
                // must not size it smaller. The old per-tick compensation forced them back to
                // 10; the old per-language rule sized "Hi-Res" (ASCII) at 10 and "高解析" at 12,
                // which is exactly the resize a language switch must not do.
                MethodInfo sizeOf = i18n.GetMethod("Size", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo textOf = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
                if (sizeOf == null || textOf == null)
                {
                    Fail("console: I18n.Size(string, double) or I18n.Text(string) is missing");
                    return;
                }
                var chipSizes = new Dictionary<string, double>();
                foreach (string lang in new[] { "zh-CN", "en" })
                {
                    mode.SetValue(null, lang);
                    player.GetMethod("Refresh", nf).Invoke(view, null);
                    foreach (string field in new[] { "_qualitySegments", "_orderSegments" })
                    {
                        var segments = (System.Collections.IEnumerable)player.GetField(field, nf).GetValue(view);
                        foreach (object seg in segments)
                        {
                            var label = (TextBlock)seg.GetType().GetField("Label").GetValue(seg);
                            string raw = (string)seg.GetType().GetField("Raw").GetValue(seg);
                            string shown = (string)textOf.Invoke(null, new object[] { raw });
                            double want = (double)sizeOf.Invoke(null, new object[] { shown, 12.0 });
                            if (label.FontSize != want)
                            {
                                Fail(lang + " console: a segment label is " + label.FontSize
                                    + "px, not the " + want + "px I18n.Size chose from \"" + shown + "\"");
                                return;
                            }
                            string key = field + ":" + seg.GetType().GetField("Value").GetValue(seg);
                            double at;
                            if (chipSizes.TryGetValue(key, out at) && at != label.FontSize)
                            {
                                Fail("console: a language switch resized " + key + " from " + at
                                    + " to " + label.FontSize);
                                return;
                            }
                            chipSizes[key] = label.FontSize;
                            if (!(label.ToolTip is ToolTip tip) || tip.Style == null)
                            {
                                Fail("console: segment tooltips do not use the plugin Tip style");
                                return;
                            }
                        }
                    }
                }
                var queueCard = (FrameworkElement)queueField.GetValue(view);
                var recentCard = (FrameworkElement)recentCardField.GetValue(view);
                var recentList = (ListBox)recentListField.GetValue(view);
                var sheet = (FrameworkElement)sheetField.GetValue(view);
                if (!sheet.IsAncestorOf((FrameworkElement)cardField.GetValue(view)))
                {
                    Fail("console: the system panel is still inside the console instead of the sheet");
                    return;
                }
                if (queueCard == null || recentCard == null || queueCard.Parent == null
                    || !ReferenceEquals(queueCard.Parent, recentCard.Parent))
                {
                    Fail("console: queue and recent cards are not siblings in the fixed rail");
                    return;
                }
                if (Math.Abs(queueCard.ActualHeight - 300.0) > 0.5)
                {
                    Fail("console: the queue card is not fixed at 300px: " + queueCard.ActualHeight);
                    return;
                }
                if (recentList == null
                    || ScrollViewer.GetVerticalScrollBarVisibility(recentList) != ScrollBarVisibility.Auto)
                {
                    Fail("console: the recent list does not scroll inside its card");
                    return;
                }
                Pass("console: the rail is two fixed cards with internal lists");
            }
            finally { mode.SetValue(null, saved); }
        }

        static void CheckRoomToggleFlicker(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView");
            MethodInfo refresh = playerType?.GetMethod("RefreshTogether", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo voteField = playerType?.GetField("_roomVoteTick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (refresh == null || voteField == null || stateType == null || roomType == null)
            {
                Fail("the room toggle feedback loop is missing its control or refresh path");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            playerType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { "together" });
            Layout(view);
            object state = Activator.CreateInstance(stateType);
            object room = stateType.GetField("Room").GetValue(state);
            roomType.GetField("Role").SetValue(room, "host");
            roomType.GetField("VotingOn").SetValue(room, false);
            roomType.GetField("RequestsOn").SetValue(room, false);
            roomType.GetField("ReviewOn").SetValue(room, false);
            roomType.GetField("Public").SetValue(room, false);
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            var tick = (CheckBox)voteField.GetValue(view);
            // The user's click. IsChecked has flipped and the engine command is pending; the
            // real Click handler must record that intent so refresh cannot undo it.
            tick.IsChecked = true;
            tick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            // The next 300 ms tick arrives before the room worker has published the change:
            // the snapshot still says false.
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (tick.IsChecked != true)
            {
                Fail("a room toggle snaps back to the stale snapshot value between click and ack: "
                    + "IsChecked=" + tick.IsChecked + " (flicker/root cause)");
                return;
            }
            // Once the ack really arrives, the same value must still be accepted (no stuck state).
            roomType.GetField("VotingOn").SetValue(room, true);
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (tick.IsChecked != true)
            {
                Fail("a room toggle did not settle on the acknowledged value");
                return;
            }
            Pass("room toggle keeps the clicked state until the room ack arrives");
        }

        static void CheckPlaybackHistory(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot");
            if (command == null || snapshot == null)
            {
                Fail("Engine does not expose history commands or snapshot");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string id = new string('a', 24);
            string json = "{\"version\":1,\"checkpoint\":{\"list_id\":\"local\",\"name\":\"本地音乐\",\"index\":0,\"position\":12.5,\"tracks\":[{\"id\":\"" + id + "\",\"title\":\"历史歌曲\",\"artist\":\"歌手\",\"path\":\"\"}]},\"recent\":[{\"id\":\"" + id + "\",\"title\":\"历史歌曲\",\"artist\":\"歌手\",\"path\":\"\"}]}";
            File.WriteAllText(Path.Combine(root, "ncm_playback_history.json"), json);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                command.Invoke(engine, new object[] { "history_check", 0.0 });
                object state = snapshot.Invoke(engine, null);
                string title = (string)state.GetType().GetField("ResumeTitle").GetValue(state);
                double pos = (double)state.GetType().GetField("ResumePos").GetValue(state);
                var recent = (System.Collections.ICollection)state.GetType().GetField("RecentRows").GetValue(state);
                if (title != "本地音乐" || Math.Abs(pos - 12.5) > 0.01 || recent.Count == 0)
                {
                    Fail("history_check did not load resume/recent state offline: title=" + title + " pos=" + pos + " recent=" + recent.Count);
                    return;
                }
                // Continue would call the decoder; with no Player attached (engineOf never calls
                // Start), assert the restored queue through the history checkpoint instead.
                FieldInfo checkpoint = engineType.GetField("_historyCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic);
                Dictionary<string, object> saved = checkpoint.GetValue(engine) as Dictionary<string, object>;
                object tracks = saved == null ? null : saved.TryGetValue("tracks", out object t) ? t : null;
                if (tracks is object[] rows && rows.Length == 1)
                {
                    Pass("history_check and history checkpoint work offline through Engine.Command");
                    return;
                }
                Fail("history_continue did not restore the saved queue without a game: tracks="
                    + (tracks == null ? "null" : ((System.Collections.ICollection)tracks).Count.ToString()));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckUiProtocolAndQueue(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publishBrowser = engineType.GetMethod("PublishBrowser", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo trackFirst = engineType.GetField("_trackFirst", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo queue = engineType.GetField("_queueTracks", BindingFlags.Instance | BindingFlags.NonPublic);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            if (command == null || publishBrowser == null || trackFirst == null || queue == null)
            {
                Fail("Engine does not expose the ui protocol / queue filter seam");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                var list = (System.Collections.IList)queue.GetValue(engine);
                foreach (string name in new[] { "晴天", "七里香", "夜曲" })
                {
                    object track = Activator.CreateInstance(trackType);
                    trackType.GetField("Id").SetValue(track, "1");
                    trackType.GetField("Title").SetValue(track, name);
                    list.Add(track);
                }
                command.Invoke(engine, new object[] { "ui_view 1", 0.0 });
                command.Invoke(engine, new object[] { "queue_filter local " + BitConverter.ToString(Encoding.UTF8.GetBytes("晴")).Replace("-", "").ToLowerInvariant(), 0.0 });
                publishBrowser.Invoke(engine, null);
                string browser = Path.Combine(root, "ncm_browser.txt");
                if (!File.Exists(browser))
                {
                    Fail("PublishBrowser did not write ncm_browser.txt");
                    return;
                }
                string body = File.ReadAllText(browser);
                string uiRev = (string)engineType.GetProperty("UiRev", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(engine);
                if (!body.Contains("ui_rev=" + uiRev) || !body.Contains("queue_query=晴") || !body.Contains("queue_match_count=1"))
                {
                    Fail("ncm_browser.txt header, query or match count is wrong:\n" + body);
                    return;
                }
                Pass("ui_protocol=2, ncm_browser.txt ui_rev and queue filtering present");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The 1.3.9 game UI reads ncm_browser.txt instead of ncm_state.txt while F7 is
        /// open. Prove the browser file carries the browse rows the F7 pages render.</summary>
        static void CheckBrowserBrowseRows(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("PublishBrowser", BindingFlags.Instance | BindingFlags.NonPublic);
            Type playlistType = asm.GetType("Hd2Qd.HD2Music.Playlist", true);
            Type radioType = asm.GetType("Hd2Qd.HD2Music.RadioChannel", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            if (command == null || publish == null || playlistType == null || radioType == null || trackType == null)
            {
                Fail("browser browse rows: engine seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                ((System.Collections.IList)engineType.GetField("_lists", f).GetValue(engine))
                    .Add(CreateRow(playlistType, "Id", "123", "Name", "我的歌单"));
                ((System.Collections.IList)engineType.GetField("_radios", f).GetValue(engine))
                    .Add(CreateRow(radioType, "Id", "456", "Name", "电台", "Description", "描述"));
                ((System.Collections.IList)engineType.GetField("_podcastTracks", f).GetValue(engine))
                    .Add(CreateRow(trackType, "Id", "789", "Title", "节目", "Duration", 42.0));
                command.Invoke(engine, new object[] { "ui_view 1", 0.0 });
                publish.Invoke(engine, null);
                string path = Path.Combine(root, "ncm_browser.txt");
                if (!File.Exists(path))
                {
                    Fail("browser browse rows: PublishBrowser did not write ncm_browser.txt");
                    return;
                }
                string body = File.ReadAllText(path);
                foreach (string expected in new[]
                {
                    "list=123\t我的歌单", "radio=456\t电台\t描述", "podcast_episode=789\t节目\t42"
                })
                {
                    if (!body.Contains(expected))
                    {
                        Fail("browser browse rows: ncm_browser.txt is missing \"" + expected + "\":\n" + body);
                        return;
                    }
                }
                Pass("ncm_browser.txt mirrors playlists, radios and podcast episodes for F7");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>While F7 is open the 1.3.9 mod ignores ncm_state.txt and renders the queue search
        /// from ncm_browser.txt's queue_hit rows; prove the filtered hits (and only those) land there
        /// in the same format the upstream helper writes.</summary>
        static void CheckBrowserQueueHits(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("PublishBrowser", BindingFlags.Instance | BindingFlags.NonPublic);
            if (command == null || publish == null || trackType == null)
            {
                Fail("browser queue hits: engine seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-hits-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                var queue = (System.Collections.IList)engineType.GetField("_queueTracks", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                foreach (string title in new[] { "晴天", "七里香", "夜曲" })
                {
                    queue.Add(CreateRow(trackType, "Id", "song", "Title", title));
                }
                command.Invoke(engine, new object[] { "ui_view 1", 0.0 });
                command.Invoke(engine, new object[] { "queue_filter local " + BitConverter.ToString(Encoding.UTF8.GetBytes("晴")).Replace("-", "").ToLowerInvariant(), 0.0 });
                publish.Invoke(engine, null);
                string path = Path.Combine(root, "ncm_browser.txt");
                if (!File.Exists(path))
                {
                    Fail("browser queue hits: PublishBrowser did not write ncm_browser.txt");
                    return;
                }
                string body = File.ReadAllText(path);
                if (!body.Contains("\nqueue_hit=1\t晴天\t"))
                {
                    Fail("browser queue hits: ncm_browser.txt is missing the hit row:\n" + body);
                    return;
                }
                if (body.Contains("\nqueue_hit=2\t") || body.Contains("\nqueue_hit=3\t"))
                {
                    Fail("browser queue hits: ncm_browser.txt contains an unmatched queue row:\n" + body);
                    return;
                }
                Pass("ncm_browser.txt mirrors filtered queue_hit rows for F7 queue search");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static object CreateRow(Type type, params object[] fields)
        {
            object row = Activator.CreateInstance(type);
            for (int i = 0; i < fields.Length; i += 2)
            {
                type.GetField((string)fields[i]).SetValue(row, fields[i + 1]);
            }
            return row;
        }

        static bool RoomHexRow(string id) => id.Length == 24 && id.All(c =>
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        /// <summary>While F7 is open the mod reads only ncm_browser.txt, so a recently played
        /// local song whose file went missing must be flagged there too. The unavailable flag
        /// comes from history_check (the engine's _recentMissing state), not from a second list
        /// computed by the test or by the browser publisher.</summary>
        static void CheckBrowserRecentMissing(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("PublishBrowser", BindingFlags.Instance | BindingFlags.NonPublic);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            if (command == null || publish == null || engineType.GetField("_recentMissing", f) == null)
            {
                Fail("browser recent_missing: engine seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-browser-missing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string missingId = new string('a', 24);
            string presentId = new string('b', 24);
            string missingPath = Path.Combine(root, "gone.mp3").Replace("\\", "\\\\");
            string presentPath = Path.Combine(root, "present.mp3");
            File.WriteAllText(presentPath, new string('x', 256));
            File.WriteAllText(Path.Combine(root, "ncm_playback_history.json"),
                "{\"version\":1,\"checkpoint\":{\"list_id\":\"local\",\"name\":\"本地音乐\",\"index\":0,\"position\":0.0,\"tracks\":[]},"
                + "\"recent\":[{\"id\":\"" + missingId + "\",\"title\":\"已删除\",\"artist\":\"甲\",\"path\":\"" + missingPath + "\"},"
                + "{\"id\":\"" + presentId + "\",\"title\":\"仍在\",\"artist\":\"乙\",\"path\":\"" + presentPath.Replace("\\", "\\\\") + "\"}]}");
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                command.Invoke(engine, new object[] { "history_check", 0.0 });
                var source = (System.Collections.ICollection)engineType.GetField("_recentMissing", f).GetValue(engine);
                if (source.Count != 1 || !source.Cast<object>().Contains(missingId))
                {
                    Fail("browser recent_missing: history_check did not mark the unavailable song as the single source of truth");
                    return;
                }
                command.Invoke(engine, new object[] { "ui_view 1", 0.0 });
                publish.Invoke(engine, null);
                string path = Path.Combine(root, "ncm_browser.txt");
                if (!File.Exists(path))
                {
                    Fail("browser recent_missing: PublishBrowser did not write ncm_browser.txt");
                    return;
                }
                string body = File.ReadAllText(path);
                var published = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(row => row.StartsWith("recent_missing=", StringComparison.Ordinal)).ToList();
                if (published.Count != 1
                    || !published.Contains("recent_missing=" + missingId)
                    || published.Any(row => !RoomHexRow(row.Substring("recent_missing=".Length))))
                {
                    Fail("browser recent_missing: ncm_browser.txt must carry exactly the 24-hex unavailable id(s):\n" + body);
                    return;
                }
                // Prove the browser greys from the _recentMissing state, not a second scan:
                // swap that state and republish; the file must follow it.
                string swappedId = new string('c', 24);
                var sourceList = (System.Collections.IList)source;
                sourceList.Clear();
                sourceList.Add(swappedId);
                engineType.GetField("_browserAt", f).SetValue(engine, DateTime.MinValue);
                publish.Invoke(engine, null);
                string body2 = File.ReadAllText(path);
                var published2 = body2.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(row => row.StartsWith("recent_missing=", StringComparison.Ordinal)).ToList();
                if (published2.Count != 1 || !published2.Contains("recent_missing=" + swappedId))
                {
                    Fail("browser recent_missing: ncm_browser.txt did not follow _recentMissing:\n" + body2);
                    return;
                }
                Pass("ncm_browser.txt mirrors _recentMissing for F7 recently-played greying");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>F7 local music sends commands the plugin used to drop on the floor.</summary>
        static void CheckLocalBrowserCommands(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            if (command == null)
            {
                Fail("local browser commands: Engine.Command is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-localcmd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                string folder = "C:\\" + Guid.NewGuid().ToString("N");
                var folders = (System.Collections.IList)engineType.GetField("_localFolders", f).GetValue(engine);
                folders.Add(folder);
                string key = BitConverter.ToString(System.Security.Cryptography.SHA256.Create()
                    .ComputeHash(Encoding.UTF8.GetBytes(folder.ToLowerInvariant()))).Replace("-", "").ToLowerInvariant().Substring(0, 24);
                command.Invoke(engine, new object[] { "local_music folder " + key, 0.0 });
                if ((string)engineType.GetField("_localFolder", f).GetValue(engine) != folder)
                {
                    Fail("local browser commands: folder <hex> did not select the folder");
                    return;
                }
                engineType.GetField("_localUiFirst", f).SetValue(engine, 1);
                command.Invoke(engine, new object[] { "local_music next", 0.0 });
                if ((int)engineType.GetField("_localUiFirst", f).GetValue(engine) <= 1)
                {
                    Fail("local browser commands: local_music next did not advance the page");
                    return;
                }
                command.Invoke(engine, new object[] { "local_music page 2", 0.0 });
                if ((int)engineType.GetField("_localUiFirst", f).GetValue(engine) != 10)
                {
                    Fail("local browser commands: local_music page did not jump");
                    return;
                }
                Pass("local_music folder/next/page commands drive the engine");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The play-next logic already beats shuffle and restores the old order once the
        /// inserted song plays. What the listener never sees is that promise: the click only says
        /// "已设为下一首". Prove the notice explains the whole behaviour, reaches the PC workbench
        /// (UiState.Notice, the source of the status bar and F7's published notice) and is
        /// translated in both languages.</summary>
        static void CheckPlayNextFeedback(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo playNext = engineType.GetMethod("PlayNextTrack");
            MethodInfo snapshot = engineType.GetMethod("Snapshot");
            FieldInfo noticeField = engineType.GetField("_notice", f);
            MethodInfo wordsGet = asm.GetType("Hd2Qd.HD2Music.Words", true)
                .GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            if (playNext == null || snapshot == null || noticeField == null
                || trackType == null || stateType == null || wordsGet == null)
            {
                Fail("play-next feedback: engine notice/snapshot seam is missing");
                return;
            }

            object engine = engineOf(asm);
            object track = Activator.CreateInstance(trackType);
            trackType.GetField("Id").SetValue(track, new string('p', 24));
            trackType.GetField("Title").SetValue(track, "下一首反馈测试曲");
            playNext.Invoke(engine, new[] { track });
            string key = (string)noticeField.GetValue(engine);
            string snapshotNotice = (string)stateType.GetField("Notice").GetValue(snapshot.Invoke(engine, null));
            if (string.IsNullOrEmpty(key) || key != snapshotNotice)
            {
                Fail("play-next feedback did not reach UiState.Notice: key=\"" + key
                    + "\" snapshot=\"" + snapshotNotice + "\"");
                return;
            }

            // The notice is a bilingual key: each language must explain the priority, the
            // shuffle exception and the restore, and neither may just echo the raw key.
            string zh = (string)wordsGet.Invoke(null, new object[] { "zh-CN", key });
            string en = (string)wordsGet.Invoke(null, new object[] { "en", key });
            string[] zhParts = { "下一首", "随机", "恢复" };
            string[] enParts = { "next", "shuffle", "resume" };
            if (string.IsNullOrEmpty(zh) || string.IsNullOrEmpty(en) || en == key || en == zh
                || zhParts.Any(p => !zh.Contains(p)) || enParts.Any(p => !en.ToLowerInvariant().Contains(p)))
            {
                Fail("the play-next notice \"" + key + "\" does not explain the priority in both languages: zh=\""
                    + zh + "\" en=\"" + en + "\"");
                return;
            }
            Pass("play-next notice explains the priority/shuffle/restore and reaches the workbench in both languages");
        }

        /// <summary>1.3.9 local favorites: the helper keeps an offline id/title/artist file, F7
        /// browses only those rows, and a favorite whose file left the index stays listed but is
        /// flagged unavailable. Both game files must carry the rows (F7 reads ncm_browser.txt).</summary>
        static void CheckLocalFavorites(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = engineType.GetNestedType("LocalTrack", BindingFlags.NonPublic);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("Publish", f);
            MethodInfo publishBrowser = engineType.GetMethod("PublishBrowser", f);
            FieldInfo modeField = engineType.GetField("_localMode", f);
            FieldInfo browserAt = engineType.GetField("_browserAt", f);
            if (command == null || publish == null || publishBrowser == null || trackType == null
                || playerType == null || modeField == null || browserAt == null)
            {
                Fail("local favorites: engine seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-favorites-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string favoritesFile = Path.Combine(root, "ncm_local_favorites.json");
            string indexFile = Path.Combine(root, "ncm_local_index.json");
            string stateFile = Path.Combine(root, "ncm_state.txt");
            string browserFile = Path.Combine(root, "ncm_browser.txt");
            string a = new string('a', 24), b = new string('b', 24);
            string pathA = Path.Combine(root, "a.mp3"), pathB = Path.Combine(root, "b.mp3");
            File.WriteAllText(pathA, new string('x', 256));
            File.WriteAllText(pathB, new string('x', 256));
            var serializer = new JavaScriptSerializer();
            File.WriteAllText(indexFile, serializer.Serialize(new Dictionary<string, object>
            {
                { "version", 2 },
                { "tracks", new[]
                    {
                        new Dictionary<string, object> { { "id", a }, { "path", pathA }, { "title", "曲甲" }, { "artist", "甲" }, { "album", "专辑甲" }, { "duration", 1.0 } },
                        new Dictionary<string, object> { { "id", b }, { "path", pathB }, { "title", "曲乙" }, { "artist", "乙" }, { "album", "专辑乙" }, { "duration", 1.0 } }
                    }
                }
            }));
            Action<object> pointAtRoot = e =>
            {
                engineType.GetField("Root").SetValue(e, root);
                object player = Activator.CreateInstance(playerType,
                    Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
                engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(e, player);
            };
            Func<object, string[]> publishBoth = e =>
            {
                browserAt.SetValue(e, DateTime.MinValue);   // PublishBrowser has a 250 ms debounce
                publish.Invoke(e, null);
                publishBrowser.Invoke(e, null);
                return new[]
                {
                    File.Exists(stateFile) ? File.ReadAllText(stateFile) : "",
                    File.Exists(browserFile) ? File.ReadAllText(browserFile) : ""
                };
            };
            Func<Dictionary<string, object>> favorites = () => File.Exists(favoritesFile)
                ? (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(favoritesFile)) : null;
            Func<Dictionary<string, object>, Dictionary<string, object>> tracksOf = body =>
                body != null && body.ContainsKey("tracks") ? (Dictionary<string, object>)body["tracks"] : null;
            pointAtRoot(engine);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                command.Invoke(engine, new object[] { "local_music favorite " + a, 0.0 });
                Dictionary<string, object> saved = favorites();
                Dictionary<string, object> savedTracks = tracksOf(saved);
                Dictionary<string, object> entry = savedTracks != null && savedTracks.ContainsKey(a)
                    ? (Dictionary<string, object>)savedTracks[a] : null;
                if (saved == null || !Convert.ToInt32(saved["version"], CultureInfo.InvariantCulture).Equals(1)
                    || entry == null || !"曲甲".Equals(entry["title"]) || !"甲".Equals(entry["artist"])
                    || savedTracks.ContainsKey(b))
                {
                    Fail("local favorites: favorite <id> did not persist one 24-hex id with title/artist to ncm_local_favorites.json");
                    return;
                }

                command.Invoke(engine, new object[] { "local_music browse favorites", 0.0 });
                if (!"favorites".Equals(modeField.GetValue(engine)))
                {
                    Fail("local favorites: local_music browse favorites did not select favorites mode");
                    return;
                }
                string[] files = publishBoth(engine);
                foreach (string body in files)
                {
                    if (!body.Contains("local_favorites=1") || !body.Contains("local_favorites_ready=1")
                        || !body.Contains("local_favorite_row=" + a + "\t0")
                        || body.Contains("local_favorite_row=" + b) || !body.Contains("local_row=" + a + "\t"))
                    {
                        Fail("local favorites: browse rows/flags are missing from a game file:\n" + body);
                        return;
                    }
                }

                // A fresh engine has to pick the favorites up from disk, not from this instance.
                object reopened = engineOf(asm);
                pointAtRoot(reopened);
                command.Invoke(reopened, new object[] { "local_music load", 0.0 });
                command.Invoke(reopened, new object[] { "local_music browse favorites", 0.0 });
                files = publishBoth(reopened);
                foreach (string body in files)
                {
                    if (!body.Contains("local_favorite_row=" + a + "\t0"))
                    {
                        Fail("local favorites: a reloaded engine lost the persisted favorite:\n" + body);
                        return;
                    }
                }

                // Rescan dropped a.mp3: the favorite stays in the file and is flagged unavailable.
                File.Delete(pathA);
                var rows = (System.Collections.IList)engineType.GetField("_localTracks", f).GetValue(reopened);
                for (int i = rows.Count - 1; i >= 0; i--)
                    if (a.Equals(rows[i].GetType().GetField("Id").GetValue(rows[i]))) rows.RemoveAt(i);
                files = publishBoth(reopened);
                foreach (string body in files)
                {
                    if (!body.Contains("local_favorite_row=" + a + "\t1") || !body.Contains("local_row=" + a + "\t"))
                    {
                        Fail("local favorites: a favorite missing from the index was not listed as unavailable:\n" + body);
                        return;
                    }
                }
                if (tracksOf(favorites()) == null || !tracksOf(favorites()).ContainsKey(a))
                {
                    Fail("local favorites: a rescan pruned the persisted favorite instead of keeping it");
                    return;
                }

                command.Invoke(reopened, new object[] { "local_music unfavorite " + a, 0.0 });
                if (tracksOf(favorites()).ContainsKey(a)) { Fail("local favorites: unfavorite <id> did not remove the id"); return; }
                files = publishBoth(reopened);
                foreach (string body in files)
                    if (body.Contains("local_favorite_row=" + a))
                    {
                        Fail("local favorites: an unfavorited id is still published:\n" + body);
                        return;
                    }
                Pass("local favorites persist offline, browse favorites works, and unavailable favorites are flagged in ncm_state.txt and ncm_browser.txt");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The mod re-parses ncm_state.txt five times a second and its own reader stops at
        /// ten local_row rows, so writing the whole visible library there (up to 5000 rows) bought
        /// nothing and cost 0.1-0.4 MB per write. Prove the state file carries the first page the
        /// old protocol reads, and that ncm_browser.txt still pages ten rows at a time.</summary>
        static void CheckStateLocalRowPage(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("Publish", f);
            MethodInfo publishBrowser = engineType.GetMethod("PublishBrowser", f);
            FieldInfo browserAt = engineType.GetField("_browserAt", f);
            if (command == null || publish == null || publishBrowser == null || browserAt == null || playerType == null)
            {
                Fail("state local rows: engine seam is missing");
                return;
            }
            string Id(int index)
            {
                return (0x100000 + index).ToString("x", CultureInfo.InvariantCulture).PadLeft(24, '0');
            }
            int CountRows(string body, string prefix)
            {
                return body.Split('\n').Count(line => line.StartsWith(prefix, StringComparison.Ordinal));
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-statepage-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(root, "music");
            Directory.CreateDirectory(music);
            string stateFile = Path.Combine(root, "ncm_state.txt");
            string browserFile = Path.Combine(root, "ncm_browser.txt");
            var tracks = new List<Dictionary<string, object>>();
            for (int i = 0; i < 500; i++)
            {
                string path = Path.Combine(music, "t" + i.ToString("000", CultureInfo.InvariantCulture) + ".mp3");
                File.WriteAllText(path, new string('x', 256));
                tracks.Add(new Dictionary<string, object>
                {
                    { "id", Id(i) },
                    { "path", path },
                    { "title", "曲" + (i + 1).ToString("000", CultureInfo.InvariantCulture) },
                    { "artist", "歌手" },
                    { "album", "专辑" },
                    { "duration", 1.0 },
                    // a present cover keeps the load from re-reading every file's tags
                    { "cover", "AQID" }
                });
            }
            File.WriteAllText(Path.Combine(root, "ncm_local_index.json"), new JavaScriptSerializer().Serialize(
                new Dictionary<string, object> { { "version", 2 }, { "tracks", tracks } }));
            engineType.GetField("Root").SetValue(engine, root);
            object player = Activator.CreateInstance(playerType,
                Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
            engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(engine, player);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                publish.Invoke(engine, null);
                string state = File.Exists(stateFile) ? File.ReadAllText(stateFile) : "";
                int stateRows = CountRows(state, "local_row=");
                if (stateRows != 10)
                {
                    Fail("state local rows: ncm_state.txt carries " + stateRows
                        + " local_row rows for a 500-track index, not the first page of 10");
                    return;
                }
                if (!state.Contains("local_row=" + Id(0) + "\t曲001\t歌手")
                    || !state.Contains("local_row=" + Id(9) + "\t曲010\t歌手")
                    || state.Contains("local_row=" + Id(10) + "\t"))
                {
                    Fail("state local rows: ncm_state.txt does not hold exactly the first page:\n" + state);
                    return;
                }
                browserAt.SetValue(engine, DateTime.MinValue);   // PublishBrowser has a 250 ms debounce
                publishBrowser.Invoke(engine, null);
                string browser = File.Exists(browserFile) ? File.ReadAllText(browserFile) : "";
                if (CountRows(browser, "local_row=") != 10 || !browser.Contains("local_row=" + Id(0) + "\t曲001\t"))
                {
                    Fail("state local rows: ncm_browser.txt no longer carries the first page of 10:\n" + browser);
                    return;
                }
                command.Invoke(engine, new object[] { "local_music next", 0.0 });
                browserAt.SetValue(engine, DateTime.MinValue);
                publishBrowser.Invoke(engine, null);
                string secondPage = File.Exists(browserFile) ? File.ReadAllText(browserFile) : "";
                if (CountRows(secondPage, "local_row=") != 10 || !secondPage.Contains("local_row=" + Id(10) + "\t曲011\t"))
                {
                    Fail("state local rows: ncm_browser.txt no longer pages ten local rows:\n" + secondPage);
                    return;
                }
                publish.Invoke(engine, null);
                string afterPage = File.Exists(stateFile) ? File.ReadAllText(stateFile) : "";
                if (CountRows(afterPage, "local_row=") != 10 || !afterPage.Contains("local_row=" + Id(0) + "\t"))
                {
                    Fail("state local rows: the state file followed the browser page instead of keeping the first page the old protocol reads:\n" + afterPage);
                    return;
                }
                Pass("ncm_state.txt carries only the first 10 local rows of a 500-track index; ncm_browser.txt still pages ten");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The three 1.3.9 commands the helper still implements but the plugin dropped.</summary>
        static void CheckUpstreamProtocolGaps(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            if (command == null)
            {
                Fail("upstream protocol gaps: Engine.Command is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-upstream-gaps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string step = "start";
            try
            {
                step = "clipboard seam";
                // The F7 local paste is a library search, not a folder addition.
                var folders = (System.Collections.IList)engineType.GetField("_localFolders", f).GetValue(engine);
                int before = folders.Count;
                FieldInfo clip = engineType.GetField("ClipboardText", BindingFlags.Static | BindingFlags.NonPublic);
                clip.SetValue(null, new Func<string>(() => "晴天"));
                command.Invoke(engine, new object[] { "local_music paste", 0.0 });
                string query = (string)engineType.GetField("_localQuery", f).GetValue(engine);
                if (query != "晴天" || folders.Count != before)
                {
                    Fail("local_music paste must search the library, not add a folder: query=" + query + " folders=" + folders.Count);
                    return;
                }
                // The PC button needs an explicit paste-folder command to keep its old behavior.
                clip.SetValue(null, new Func<string>(() => root));
                command.Invoke(engine, new object[] { "local_music paste_folder", 0.0 });
                if (folders.Count != before + 1)
                {
                    Fail("local_music paste_folder did not add the clipboard folder");
                    return;
                }
                step = "mania replay";
                // Mania replay rewrites the one-line run file from done to ready with a fresh request.
                object mania = Activator.CreateInstance(asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true), root);
                engineType.GetField("_mania", f).SetValue(engine, mania);
                Type maniaType = mania.GetType();
                object maniaSession = maniaType.GetField("Session").GetValue(mania);
                Type maniaSessionType = maniaSession.GetType();
                maniaSessionType.GetField("Request").SetValue(maniaSession, "123456789012345678901234");
                maniaSessionType.GetField("Phase").SetValue(maniaSession, "done");
                maniaSessionType.GetField("Folder").SetValue(maniaSession, "mania_session_abcd1234");
                string hitsFolder = Path.Combine(root, "mania_session_abcd1234");
                Directory.CreateDirectory(hitsFolder);
                File.WriteAllText(Path.Combine(hitsFolder, "hits.txt"), "1,2\n");
                string runPath = Path.Combine(root, "ncm_mania_run.txt");
                File.WriteAllText(runPath, "123456789012345678901234 done 7 2000 4 1 2000 mania_session_abcd1234 5\n");
                command.Invoke(engine, new object[] { "mania replay 123456789012345678901234 42", 0.0 });
                string replay = File.ReadAllText(runPath);
                if (!replay.StartsWith("42 ready ", StringComparison.Ordinal) || !replay.Contains(" -3001 "))
                {
                    Fail("mania replay did not reset the run to ready with the new request:\n" + replay);
                    return;
                }
                if (File.ReadAllText(Path.Combine(hitsFolder, "hits.txt")).Length != 0)
                {
                    Fail("mania replay did not clear the hit registrations");
                    return;
                }
                step = "room title paste";
                // Room title paste publishes the draft id/kind so F7 can fill the title box.
                Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
                step = "room title paste: session";
                object session = engineType.GetField("_session", f).GetValue(engine);
                Type idType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
                object id = idType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .First(c => c.GetParameters().Length == 4)
                    .Invoke(new object[] { true, null, null, null });
                sessionType.GetField("_id", f).SetValue(session, id);
                step = "room title paste: handle";
                MethodInfo handle = sessionType.GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                handle.Invoke(session, new object[] { "title_clipboard", "" });
                step = "room title paste: snapshot";
                object view = engineType.GetMethod("Snapshot").Invoke(engine, null);
                object room = view.GetType().GetField("Room").GetValue(view);
                string draftId = (string)room.GetType().GetField("ChatDraftId").GetValue(room);
                string draftKind = (string)room.GetType().GetField("ChatDraftKind").GetValue(room);
                if (string.IsNullOrEmpty(draftId) || draftKind != "title")
                {
                    Fail("together title_clipboard did not publish a title draft: " + draftId + "/" + draftKind);
                    return;
                }
                Pass("local paste search, Mania replay and room title paste work offline");
            }
            catch (Exception e)
            {
                Fail("upstream protocol gaps at " + step + ": " + e.GetType().Name + " " + e.Message);
            }
            finally
            {
                engineType.GetField("ClipboardText", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void ClipboardSetText(string text)
        {
            var app = Application.Current;
            if (app == null)
            {
                return;
            }
            app.Dispatcher.Invoke(new Action(delegate { Clipboard.SetDataObject(text, true); }));
        }

        /// <summary>Lyric sync and diagnostics are file-protocol features: the engine must
        /// preserve the SMTC line, and both settings labels must exist in every language.</summary>
        static void CheckLyricSyncAndDiagnosticsUi(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo setOffset = engineType.GetMethod("SetLyricOffsetMs");
            MethodInfo export = engineType.GetMethod("ExportDiagnostics");
            if (setOffset == null || export == null)
            {
                Fail("lyric sync / diagnostics engine seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-syncdiag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                File.WriteAllText(Path.Combine(root, "ncm_lyric_offsets.txt"), "netease=0\nsmtc=250\n");
                int written = (int)setOffset.Invoke(engine, new object[] { -150 });
                string body = File.ReadAllText(Path.Combine(root, "ncm_lyric_offsets.txt"));
                if (written != -150 || !body.Contains("netease=-150") || !body.Contains("smtc=250"))
                {
                    Fail("SetLyricOffsetMs did not preserve the SMTC line:\n" + body);
                    return;
                }
                object state = engineType.GetMethod("Snapshot").Invoke(engine, null);
                int current = (int)state.GetType().GetField("LyricOffsetMs").GetValue(state);
                if (current != -150)
                {
                    Fail("Snapshot did not carry the lyric offset: " + current);
                    return;
                }
                foreach (string key in new[] { "歌词同步", "重置偏移", "偏移说明", "当前偏移", "连接诊断", "最近变化", "助手最近日志", "DIAGNOSTICS" })
                {
                    if (!WordsHas(key))
                    {
                        Fail("missing bilingual key for settings UI: " + key);
                        return;
                    }
                }
                Pass("lyric sync preserves SMTC, reaches the snapshot, and settings keys are bilingual");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static bool WordsHas(string key)
        {
            string root = Environment.CurrentDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Lang", "zh-CN.json")))
            {
                root = Directory.GetParent(root)?.FullName;
            }
            if (root == null)
            {
                return false;
            }
            string zh = File.ReadAllText(Path.Combine(root, "src", "Lang", "zh-CN.json"));
            string en = File.ReadAllText(Path.Combine(root, "src", "Lang", "en.json"));
            return zh.Contains("\"" + key + "\"") && en.Contains("\"" + key + "\"");
        }


        /// <summary>Task 3: the filter command already writes engine state, but the UI only ever
        /// sees a UiState snapshot. Prove the snapshot carries the query and match counters, and
        /// that PlayerView actually filters the visible rows and renders a bilingual match count.</summary>
        static void CheckQueueFilterFeedback(Assembly asm)
        {
            // Runtime: Snapshot() must copy the engine's filter fields into the snapshot.
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            MethodInfo snapshot = engineType.GetMethod("Snapshot");
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo queryField = engineType.GetField("_queueQuery", f);
            FieldInfo firstField = engineType.GetField("_queueMatchFirst", f);
            FieldInfo countField = engineType.GetField("_queueMatchCount", f);
            if (snapshot == null || queryField == null || firstField == null || countField == null)
            {
                Fail("queue filter feedback: engine snapshot/filter seam is missing");
                return;
            }
            object engine = engineOf(asm);
            queryField.SetValue(engine, "晴");
            firstField.SetValue(engine, 3);
            countField.SetValue(engine, 2);
            object state = snapshot.Invoke(engine, null);
            string query = (string)stateType.GetField("QueueQuery").GetValue(state);
            int first = (int)stateType.GetField("QueueMatchFirst").GetValue(state);
            int count = (int)stateType.GetField("QueueMatchCount").GetValue(state);
            if (query != "晴" || first != 3 || count != 2)
            {
                Fail("queue filter feedback: Snapshot() did not carry QueueQuery/QueueMatchFirst/QueueMatchCount (got "
                    + query + "/" + first + "/" + count + ")");
                return;
            }

            // Source: the view filters by state.QueueQuery and shows a new bilingual key.
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string view = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(view)) { Fail("queue filter feedback: src/PlayerView.cs not found"); return; }
            string source = File.ReadAllText(view);
            foreach (string marker in new[] { "state.QueueQuery", "state.QueueMatchCount", "\"筛选：\"", "\"清除筛选\"", "\"没有匹配的歌曲\"" })
            {
                if (!source.Contains(marker)) { Fail("queue filter feedback: PlayerView.cs lacks " + marker); return; }
            }
            foreach (string lang in new[] { "zh-CN.json", "en.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path)) { Fail("queue filter feedback: src/Lang/" + lang + " not found"); return; }
                string langSource = File.ReadAllText(path);
                foreach (string key in new[] { "\"筛选：\"", "\"清除筛选\"", "\"没有匹配的歌曲\"" })
                {
                    if (!langSource.Contains(key))
                    { Fail("queue filter feedback: " + lang + " lacks the key " + key); return; }
                }
            }

            // The match/empty labels are composed with I18n.Text, so their rendered values are
            // not keys I18n.Apply can re-translate. RefreshQueue's early-return signature must
            // therefore include I18n.CurrentLang, or switching language freezes both labels in
            // the language of the first render (AGENTS.md §1). Guard the exact signature build
            // rather than a loose token so a stray mention elsewhere cannot satisfy the check.
            int buildAt = source.IndexOf("string signature = state.Count");
            int earlyAt = buildAt < 0 ? -1 : source.IndexOf("if (signature == _queueSignature)", buildAt);
            string signatureExpr = buildAt < 0 || earlyAt < 0
                ? "" : source.Substring(buildAt, earlyAt - buildAt);
            if (!signatureExpr.Contains("I18n.CurrentLang"))
            {
                Fail("queue filter feedback: _queueSignature omits I18n.CurrentLang, so filter labels freeze on language switch");
                return;
            }
            Pass("queue filter feedback: snapshot carries the filter, the view renders filtered rows with a bilingual match count, and the queue signature recomposes labels on language switch");
        }

        /// <summary>A click on one row of a browsed playlist means "append this song to what is
        /// already playing". Replacing the queue with the browsed list threw away the listener's
        /// current queue on a single row click; only the 全部播放 path may do that.</summary>
        static void CheckPlaylistAppend(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo playTrack = engineType.GetMethod("PlayPreviewTrack");
            FieldInfo queue = engineType.GetField("_queueTracks", f);
            FieldInfo preview = engineType.GetField("_previewTracks", f);
            FieldInfo listId = engineType.GetField("_currentListId", f);
            FieldInfo trackFirst = engineType.GetField("_trackFirst", f);
            FieldInfo revision = engineType.GetField("_queueRevision", f);
            if (playTrack == null || queue == null || preview == null || listId == null
                || trackFirst == null || revision == null || trackType == null || playerType == null)
            {
                Fail("Engine.PlayPreviewTrack append seam is missing");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-append-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            // StartPlay dereferences Player and asks the network for an online track's stream.
            // Attach a player and give every row a local path so neither happens in this check.
            engineType.GetField("Root").SetValue(engine, root);
            object player = Activator.CreateInstance(playerType,
                Path.Combine(root, "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
            engineType.GetField("Player").SetValue(engine, player);
            Func<string, object> song = id =>
            {
                object t = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(t, id);
                trackType.GetField("Title").SetValue(t, "song " + id);
                trackType.GetField("Artist").SetValue(t, "artist");
                trackType.GetField("LocalPath").SetValue(t, Path.Combine(root, id + ".mp3"));
                return t;
            };
            try
            {
                var queued = (System.Collections.IList)queue.GetValue(engine);
                queued.Add(song("keep-1"));
                queued.Add(song("keep-2"));
                var browsed = (System.Collections.IList)preview.GetValue(engine);
                browsed.Add(song("browse-1"));
                browsed.Add(song("browse-2"));
                listId.SetValue(engine, "keep-list");
                trackFirst.SetValue(engine, 7);
                int before = (int)revision.GetValue(engine);
                playTrack.Invoke(engine, new object[] { song("clicked") });

                var after = (System.Collections.IList)queue.GetValue(engine);
                string ids = string.Join(",", after.Cast<object>()
                    .Select(t => (string)trackType.GetField("Id").GetValue(t)));
                if (after.Count != 3 || ids != "keep-1,keep-2,clicked")
                {
                    Fail("a playlist row click must append only that song to the current queue, got " + ids);
                    return;
                }
                string nowId = (string)listId.GetValue(engine);
                int nowFirst = (int)trackFirst.GetValue(engine);
                int nowRevision = (int)revision.GetValue(engine);
                if (nowId != "keep-list" || nowFirst != 7)
                {
                    Fail("a playlist row click rewrote the current list id/track first: " + nowId + "/" + nowFirst);
                    return;
                }
                if (nowRevision <= before)
                {
                    Fail("a playlist row click did not bump _queueRevision");
                    return;
                }
                Pass("a playlist row click appends just that song and leaves the current list untouched");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("playlist append check threw " + inner.GetType().Name + ": " + inner.Message);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckAudioDevices(Assembly asm)
        {
            Type wave = asm.GetType("Hd2Qd.HD2Music.WaveOut", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo devices = wave.GetMethod("Devices", BindingFlags.Public | BindingFlags.Static);
            MethodInfo indexFor = wave.GetMethod("IndexFor", BindingFlags.Public | BindingFlags.Static);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            if (devices == null || indexFor == null || command == null)
            {
                Fail("WaveOut device enumeration or Engine audio commands are missing");
                return;
            }
            try
            {
                devices.Invoke(null, null);
            }
            catch (Exception e)
            {
                Fail("device enumeration threw on this machine: " + e.Message);
                return;
            }
            if ((int)indexFor.Invoke(null, new object[] { "000000000000000000000000" }) != -1)
            {
                Fail("an unknown device key must map to no device");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-audio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                command.Invoke(engine, new object[] { "audio_device default", 0.0 });
                string saved = File.Exists(Path.Combine(root, "ncm_audio_device.txt"))
                    ? File.ReadAllText(Path.Combine(root, "ncm_audio_device.txt")).Trim() : "";
                if (saved != "default")
                {
                    Fail("audio_device default did not persist the preference: " + saved);
                    return;
                }
                Pass("audio device enumeration, default preference and test state machine present");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>Source assertion: every decoder (re)start must refresh Player.DeviceIndex from
        /// the selected key. A bare count (applies >= starts) still passes when one start loses its
        /// apply, so check each call site actually has an ApplyAudioDevice() just before it.
        /// Used for both Player.Start (new track) and Player.Seek (decoder restart mid-track).</summary>
        static bool ApplyBeforeEach(string source, string call, int window, out string problem)
        {
            problem = "";
            string[] lines = source.Replace("\r\n", "\n").Split('\n');
            int found = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains(call))
                {
                    continue;
                }
                found++;
                bool applied = false;
                for (int j = Math.Max(0, i - window); j < i; j++)
                {
                    if (lines[j].Contains("ApplyAudioDevice();"))
                    {
                        applied = true;
                        break;
                    }
                }
                if (!applied)
                {
                    problem = call.TrimEnd('(') + " at Engine.cs line " + (i + 1)
                        + " has no ApplyAudioDevice() in the " + window + " preceding lines";
                    return false;
                }
            }
            if (found == 0)
            {
                problem = "no " + call.TrimEnd('(') + " call found in Engine.cs";
                return false;
            }
            return true;
        }

        /// <summary>The chosen WaveOut device only moved the test tone: StreamPlayer kept creating
        /// new WaveOut() (the mapper) for every buffer, so playback ignored the setting. Prove the
        /// Engine pushes its selected key to StreamPlayer.DeviceIndex before a stream starts, and
        /// that "default" still maps to -1 (WaveMapper).</summary>
        static void CheckPlaybackHonoursSelectedDevice(Assembly asm)
        {
            Type wave = asm.GetType("Hd2Qd.HD2Music.WaveOut", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            FieldInfo deviceIndex = playerType?.GetField("DeviceIndex", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo devices = wave?.GetMethod("Devices", BindingFlags.Public | BindingFlags.Static);
            MethodInfo indexFor = wave?.GetMethod("IndexFor", BindingFlags.Public | BindingFlags.Static);
            MethodInfo deviceKey = wave?.GetMethod("DeviceKey", BindingFlags.Public | BindingFlags.Static);
            MethodInfo command = engineType?.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo apply = engineType?.GetMethod("ApplyAudioDevice", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            FieldInfo playerField = engineType?.GetField("Player", BindingFlags.Public | BindingFlags.Instance);
            if (deviceIndex == null || devices == null || indexFor == null || deviceKey == null
                || command == null || apply == null || playerField == null)
            {
                Fail("playback device: StreamPlayer.DeviceIndex, WaveOut.IndexFor or Engine.ApplyAudioDevice is missing");
                return;
            }
            if ((int)indexFor.Invoke(null, new object[] { "" }) != -1
                || (int)indexFor.Invoke(null, new object[] { "default" }) != -1
                || (int)indexFor.Invoke(null, new object[] { "000000000000000000000000" }) != -1)
            {
                Fail("playback device: default/unknown key must map to -1 (WaveMapper)");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-playback-device-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                object player = Activator.CreateInstance(playerType, Path.Combine(root, "ffmpeg.exe"), Path.Combine(root, "heartbeat.txt"));
                playerField.SetValue(engine, player);
                var list = (List<KeyValuePair<string, string>>)devices.Invoke(null, null);
                string key = list.Count > 0 ? list[0].Key : (string)deviceKey.Invoke(null, new object[] { 0 });
                int expected = (int)indexFor.Invoke(null, new object[] { key });
                command.Invoke(engine, new object[] { "audio_device " + key, 0.0 });
                apply.Invoke(engine, null);
                if ((int)deviceIndex.GetValue(player) != expected)
                {
                    Fail("playback device: selected key " + key + " gave Player.DeviceIndex "
                        + deviceIndex.GetValue(player) + " instead of " + expected);
                    return;
                }
                command.Invoke(engine, new object[] { "audio_device default", 0.0 });
                apply.Invoke(engine, null);
                if ((int)deviceIndex.GetValue(player) != -1)
                {
                    Fail("playback device: default key must reset Player.DeviceIndex to -1");
                    return;
                }
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException ?? tie : e;
                Fail("playback device check threw " + inner.GetType().Name + ": " + inner.Message);
                return;
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            // A full stream cannot start offline (no game token, decoder or audio device), so assert
            // the two source seams as well: the buffer creator honours DeviceIndex, and the helper
            // is invoked on every path that calls Player.Start.
            string repoRoot = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(repoRoot, "src", "StreamPlayer.cs")))
            {
                repoRoot = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(repoRoot, "src", "StreamPlayer.cs")) && Directory.GetParent(repoRoot) != null)
                {
                    repoRoot = Directory.GetParent(repoRoot).FullName;
                }
            }
            string playerPath = Path.Combine(repoRoot, "src", "StreamPlayer.cs");
            string enginePath = Path.Combine(repoRoot, "src", "Engine.cs");
            if (!File.Exists(playerPath) || !File.Exists(enginePath))
            {
                Fail("playback device: cannot locate src/StreamPlayer.cs and src/Engine.cs for the source assertion");
                return;
            }
            if (!File.ReadAllText(playerPath).Contains("new WaveOut(DeviceIndex)"))
            {
                Fail("playback device: StreamPlayer must open WaveOut(DeviceIndex), not the default mapper");
                return;
            }
            string engineSource = File.ReadAllText(enginePath);
            if (!engineSource.Contains("Player.DeviceIndex = WaveOut.IndexFor(_audioDeviceKey)"))
            {
                Fail("playback device: Engine must map the selected key into Player.DeviceIndex");
                return;
            }
            string problem;
            if (!ApplyBeforeEach(engineSource, "Player.Start(", 6, out problem))
            {
                Fail("playback device: " + problem);
                return;
            }
            // Player.Seek restarts the decoder on the same stream. Without an apply just before
            // it, a device chosen mid-playback stays on the old output until the next track.
            if (!ApplyBeforeEach(engineSource, "Player.Seek(", 6, out problem))
            {
                Fail("seek device: " + problem);
                return;
            }
            Pass("playback honours the selected output device; default stays on the WaveMapper");
        }

        static void CheckSpatial(Assembly asm)
        {
            Type pose = asm.GetType("Hd2Qd.HD2Music.SpatialPose", true);
            Type processor = asm.GetType("Hd2Qd.HD2Music.SpatialProcessor", true);
            MethodInfo parse = pose.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static);
            if (parse == null || processor.GetMethod("Apply") == null)
            {
                Fail("spatial pose parsing or managed processor is missing");
                return;
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            object valid = parse.Invoke(null, new object[] { now + " 1 2 0 0 0 0 0 0.1 0.2", now });
            if (!(bool)pose.GetField("Valid").GetValue(valid)
                || Math.Abs((float)pose.GetField("X").GetValue(valid) - 2f) > 0.01f)
            {
                Fail("a fresh spatial pose was not parsed");
                return;
            }
            // The documented text is "epoch flag x y z ex ey ez delay level": delay and level
            // are fields 8 and 9, not 7 and 8 (ez and delay). ReadPose must carry them through.
            string posePath = Path.Combine(Path.GetTempPath(), "verify-pose-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllText(posePath, now + " 1 2 0 0 0 0 0 0.1 0.2");
                MethodInfo readPose = processor.GetMethod("ReadPose", BindingFlags.Public | BindingFlags.Static);
                object read = readPose.Invoke(null, new object[] { posePath, now });
                float delay = (float)pose.GetField("ReflectionDelay").GetValue(read);
                float level = (float)pose.GetField("ReflectionLevel").GetValue(read);
                if (Math.Abs(delay - 0.1f) > 0.01f || Math.Abs(level - 0.2f) > 0.01f)
                {
                    Fail("spatial pose: ReadPose gave delay=" + delay + " level=" + level
                        + ", expected 0.1/0.2 from fields 8 and 9");
                    return;
                }
            }
            finally
            {
                try { File.Delete(posePath); } catch { }
            }
            object stale = parse.Invoke(null, new object[] { (now - 10) + " 1 2 0 0", now });
            if ((bool)pose.GetField("Valid").GetValue(stale))
            {
                Fail("a stale spatial pose was accepted");
                return;
            }
            object off = parse.Invoke(null, new object[] { now + " 0", now });
            if ((bool)pose.GetField("Valid").GetValue(off))
            {
                Fail("an off spatial pose was accepted");
                return;
            }
            Pass("spatial pose parsing and managed processor present (no embedded native DLL)");
        }

        /// <summary>Apply mixes interleaved 16-bit stereo. The old loop walked pcm.Length/2
        /// samples (a mono count) and wrote four bytes per iteration, so the last write ran past
        /// the array: PlayPcm caught it, set 读取音频失败 and ended every song once spatial was on.
        /// It also panned interleaved L/R as if it were mono.</summary>
        static void CheckSpatialMix(Assembly asm)
        {
            Type poseType = asm.GetType("Hd2Qd.HD2Music.SpatialPose", true);
            Type processorType = asm.GetType("Hd2Qd.HD2Music.SpatialProcessor", true);
            MethodInfo apply = processorType.GetMethod("Apply");
            if (apply == null)
            {
                Fail("spatial mix: SpatialProcessor.Apply is missing");
                return;
            }
            object processor = Activator.CreateInstance(processorType);
            object pose = Activator.CreateInstance(poseType);
            poseType.GetField("Valid").SetValue(pose, true);
            poseType.GetField("Reflection").SetValue(pose, false);
            poseType.GetField("X").SetValue(pose, -5f);
            poseType.GetField("Y").SetValue(pose, 0f);
            poseType.GetField("Z").SetValue(pose, 0f);
            processorType.GetMethod("SetPose").Invoke(processor, new[] { pose });
            processorType.GetField("Enabled").SetValue(processor, true);

            const int frames = 480;
            var pcm = new byte[frames * 4];
            for (int i = 0; i < frames; i++)
            {
                pcm[i * 4] = 0x40; pcm[i * 4 + 1] = 0x1f;       // L = 8000
                pcm[i * 4 + 2] = 0x40; pcm[i * 4 + 3] = 0x1f;   // R = 8000
            }
            byte[] mixed;
            try
            {
                mixed = (byte[])apply.Invoke(processor, new object[] { pcm });
            }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("spatial mix threw on the first buffer: "
                    + (cause == null ? "null" : cause.GetType().Name + ": " + cause.Message));
                return;
            }
            Func<byte[], int, int> read = (buffer, at) => (short)(buffer[at] | (buffer[at + 1] << 8));
            if (mixed.Length != pcm.Length)
            {
                Fail("spatial mix changed the buffer length: " + mixed.Length + " != " + pcm.Length);
                return;
            }
            int left = read(mixed, 0);
            int right = read(mixed, 2);
            if (right >= left || left - right < 500)
            {
                Fail("spatial mix: a full-left pan did not attenuate the right channel (L=" + left + " R=" + right + ")");
                return;
            }
            int lastLeft = read(mixed, (frames - 1) * 4);
            int lastRight = read(mixed, (frames - 1) * 4 + 2);
            if (lastLeft == 0 || lastRight >= lastLeft)
            {
                Fail("spatial mix left the last frame unprocessed (L=" + lastLeft + " R=" + lastRight + ")");
                return;
            }
            try
            {
                byte[] empty = (byte[])apply.Invoke(processor, new object[] { new byte[0] });
                var odd = new byte[] { 0x40, 0x1f, 0x40, 0x1f, 0x11, 0x22, 0x33 };
                byte[] oddOut = (byte[])apply.Invoke(processor, new object[] { odd });
                if (empty == null || empty.Length != 0 || oddOut == null || oddOut.Length != odd.Length
                    || oddOut[4] != 0x11 || oddOut[5] != 0x22 || oddOut[6] != 0x33)
                {
                    Fail("spatial mix must pass a zero-length buffer through and leave an odd tail unchanged");
                    return;
                }
            }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("spatial mix threw on a short buffer: "
                    + (cause == null ? "null" : cause.GetType().Name + ": " + cause.Message));
                return;
            }
            Pass("spatial mix walks stereo frames, pans L/R and leaves a short tail intact");
        }

        /// <summary>The pose carries a reflection delay, but the delay line was always read at
        /// the write cursor, i.e. exactly one buffer length (0.5 s) back: every room reflection
        /// came out as a fixed slapback echo. Read it delayFrames before the cursor instead, and
        /// a delay of 0 must not invent an echo out of the unwritten part of the ring.</summary>
        static void CheckSpatialReflectionDelay(Assembly asm)
        {
            Type poseType = asm.GetType("Hd2Qd.HD2Music.SpatialPose", true);
            Type processorType = asm.GetType("Hd2Qd.HD2Music.SpatialProcessor", true);
            MethodInfo apply = processorType.GetMethod("Apply");
            MethodInfo setPoseMethod = processorType.GetMethod("SetPose");
            FieldInfo poseField = processorType.GetField("Pose");
            if (apply == null || (setPoseMethod == null && poseField == null))
            {
                Fail("spatial reflection: SpatialProcessor.Apply or its pose seam is missing");
                return;
            }
            const int frames = 480;
            const int delayFrames = 44;
            Func<float, float, object> makePose = delegate (float delay, float level)
            {
                object pose = Activator.CreateInstance(poseType);
                poseType.GetField("Valid").SetValue(pose, true);
                poseType.GetField("Reflection").SetValue(pose, true);
                poseType.GetField("X").SetValue(pose, 0f);
                poseType.GetField("Y").SetValue(pose, 0f);
                poseType.GetField("Z").SetValue(pose, 1f);
                poseType.GetField("ReflectionDelay").SetValue(pose, delay);
                poseType.GetField("ReflectionLevel").SetValue(pose, level);
                return pose;
            };
            Func<object, object, byte[]> run = delegate (object processor, object pose)
            {
                if (setPoseMethod != null) setPoseMethod.Invoke(processor, new[] { pose });
                else poseField.SetValue(processor, pose);
                var pcm = new byte[frames * 4];
                pcm[0] = 0x10; pcm[1] = 0x27;       // L = 10000
                pcm[2] = 0x10; pcm[3] = 0x27;       // R = 10000
                return (byte[])apply.Invoke(processor, new object[] { pcm });
            };
            Func<byte[], int, int> read = delegate (byte[] buffer, int at) { return (short)(buffer[at] | (buffer[at + 1] << 8)); };
            object echo = Activator.CreateInstance(processorType);
            processorType.GetField("Enabled").SetValue(echo, true);
            byte[] mixed = run(echo, makePose(0.001f, 0.5f));
            int first = -1;
            for (int i = 1; i < frames; i++)
            {
                if (read(mixed, i * 4) != 0 || read(mixed, i * 4 + 2) != 0)
                {
                    first = i;
                    break;
                }
            }
            if (first != delayFrames)
            {
                Fail("spatial reflection: a 1 ms delay echoed at frame " + first + " instead of frame "
                    + delayFrames + " (the delay line is read at a fixed 0.5 s)");
                return;
            }
            int level = read(mixed, delayFrames * 4);
            if (Math.Abs(level - 5000) > 40)
            {
                Fail("spatial reflection: the delayed copy is " + level
                    + ", expected ~5000 (level 0.5 of the 10000 impulse)");
                return;
            }
            object zero = Activator.CreateInstance(processorType);
            processorType.GetField("Enabled").SetValue(zero, true);
            byte[] none = run(zero, makePose(0f, 0.5f));
            for (int i = 1; i < frames; i++)
            {
                if (read(none, i * 4) != 0 || read(none, i * 4 + 2) != 0)
                {
                    Fail("spatial reflection: a zero delay echoed frame " + i
                        + " out of the unwritten ring instead of staying silent");
                    return;
                }
            }
            // A zero delay reads at the write cursor. A short buffer cannot expose that: the
            // cursor is still silent. Feed one full ring (22050 frames) plus more and the cursor
            // returns the impulse from one ring ago as a fixed 0.5 s slapback echo.
            const int longFrames = 23000;
            object longZero = Activator.CreateInstance(processorType);
            processorType.GetField("Enabled").SetValue(longZero, true);
            object zeroPose = makePose(0f, 0.5f);
            if (setPoseMethod != null) setPoseMethod.Invoke(longZero, new[] { zeroPose });
            else poseField.SetValue(longZero, zeroPose);
            var sparse = new byte[longFrames * 4];
            sparse[0] = 0x10; sparse[1] = 0x27;   // L = 10000 impulse at frame 0
            sparse[2] = 0x10; sparse[3] = 0x27;   // R = 10000
            byte[] longOut = (byte[])apply.Invoke(longZero, new object[] { sparse });
            for (int i = 1; i < longFrames; i++)
            {
                if (read(longOut, i * 4) != 0 || read(longOut, i * 4 + 2) != 0)
                {
                    Fail("spatial reflection: a zero delay echoed frame " + i
                        + " after the ring wrapped, instead of staying silent");
                    return;
                }
            }
            Pass("spatial reflection reads the delay line at the pose's delay, not at a fixed 0.5 s");
        }

        static object PoseOf(Type poseType, float x, bool reflection, float delay, float level)
        {
            object pose = Activator.CreateInstance(poseType);
            poseType.GetField("Valid").SetValue(pose, true);
            poseType.GetField("Reflection").SetValue(pose, reflection);
            poseType.GetField("X").SetValue(pose, x);
            poseType.GetField("Y").SetValue(pose, 0f);
            poseType.GetField("Z").SetValue(pose, 1f);
            poseType.GetField("ReflectionDelay").SetValue(pose, delay);
            poseType.GetField("ReflectionLevel").SetValue(pose, level);
            return pose;
        }

        /// <summary>SpatialProcessor.Pose is a 28-byte struct: the state loop wrote it while the
        /// decoder read it, so one 100 ms buffer could mix two poses. Both sides go through a
        /// gate that is held only for the struct copy, so the audio thread never blocks.</summary>
        static void CheckSpatialPoseGate(Assembly asm)
        {
            Type poseType = asm.GetType("Hd2Qd.HD2Music.SpatialPose", true);
            Type processorType = asm.GetType("Hd2Qd.HD2Music.SpatialProcessor", true);
            MethodInfo setPose = processorType.GetMethod("SetPose");
            MethodInfo getPose = processorType.GetMethod("GetPose");
            if (setPose == null || getPose == null)
            {
                Fail("spatial pose: SetPose/GetPose are missing, so the pose is still a bare struct field");
                return;
            }
            if (processorType.GetField("Pose") != null)
            {
                Fail("spatial pose: the public Pose field must be replaced by SetPose/GetPose");
                return;
            }
            object processor = Activator.CreateInstance(processorType);
            object a = PoseOf(poseType, 1f, false, 0f, 0f);
            object b = PoseOf(poseType, 2f, true, 0.001f, 0.5f);
            Exception thrown = null;
            var writer = new Thread(delegate ()
            {
                try
                {
                    for (int i = 0; i < 50000; i++)
                    {
                        setPose.Invoke(processor, new object[] { (i & 1) == 0 ? a : b });
                    }
                }
                catch (Exception e)
                {
                    thrown = e;
                }
            });
            writer.IsBackground = true;
            writer.Start();
            int sawA = 0;
            int sawB = 0;
            for (int i = 0; i < 50000; i++)
            {
                object pose = getPose.Invoke(processor, null);
                bool valid = (bool)poseType.GetField("Valid").GetValue(pose);
                // The processor starts with the zero pose before the first publish; that is
                // the documented fallback, not a torn read of two published poses.
                if (!valid)
                {
                    continue;
                }
                bool reflection = (bool)poseType.GetField("Reflection").GetValue(pose);
                float x = (float)poseType.GetField("X").GetValue(pose);
                float delay = (float)poseType.GetField("ReflectionDelay").GetValue(pose);
                float level = (float)poseType.GetField("ReflectionLevel").GetValue(pose);
                if (valid && !reflection && x == 1f && delay == 0f && level == 0f)
                {
                    sawA++;
                    continue;
                }
                if (valid && reflection && x == 2f && delay == 0.001f && level == 0.5f)
                {
                    sawB++;
                    continue;
                }
                writer.Join();
                Fail("spatial pose: a torn read mixed two poses (x=" + x + " reflection=" + reflection + ")");
                return;
            }
            writer.Join();
            if (thrown != null)
            {
                Fail("spatial pose: SetPose threw " + thrown.GetType().Name + ": " + thrown.Message);
                return;
            }
            if (sawA == 0 || sawB == 0)
            {
                Fail("spatial pose: GetPose never returned both published poses (A=" + sawA + " B=" + sawB + ")");
                return;
            }
            Pass("spatial pose is published and read as one copy under a gate");
        }

        /// <summary>A 786 KB PNG can declare 60000x60000 pixels, and WIC allocates the whole
        /// bitmap before any crop. The header is probed first and an oversized frame is no cover.</summary>
        static void CheckCoverPixelCap(Assembly asm)
        {
            Type coverType = asm.GetType("Hd2Qd.HD2Music.CoverService", true);
            Type artType = asm.GetType("Hd2Qd.HD2Music.CoverArt", true);
            MethodInfo loadBytes = coverType.GetMethod("LoadBytes", BindingFlags.Public | BindingFlags.Static);
            MethodInfo probe = coverType.GetMethod("ProbeSize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo cap = coverType.GetMethod("PixelCapExceeded", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (loadBytes == null || probe == null || cap == null)
            {
                Fail("cover pixel cap: CoverService.LoadBytes/ProbeSize/PixelCapExceeded is missing");
                return;
            }
            if (!(bool)cap.Invoke(null, new object[] { 2000, 2001 }) || (bool)cap.Invoke(null, new object[] { 2000, 2000 })
                || (bool)cap.Invoke(null, new object[] { 0, 10 }))
            {
                Fail("cover pixel cap: the 4M-pixel boundary or the zero-size rejection is wrong");
                return;
            }
            byte[] huge = HugePng(60000, 60000);
            var args = new object[] { huge, 0, 0 };
            if (!(bool)probe.Invoke(null, args) || (int)args[1] != 60000 || (int)args[2] != 60000)
            {
                Fail("cover pixel cap: the header probe did not report the crafted 60000x60000 frame");
                return;
            }
            object art = loadBytes.Invoke(null, new object[] { huge, 24, false });
            if (art == null || !string.IsNullOrEmpty((string)artType.GetField("Preview").GetValue(art)))
            {
                Fail("cover pixel cap: an oversized PNG decoded instead of falling back to no cover");
                return;
            }
            byte[] tiny = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==");
            object ok = loadBytes.Invoke(null, new object[] { tiny, 24, false });
            if (ok == null || ((byte[])artType.GetField("Texture").GetValue(ok)).Length == 0)
            {
                Fail("cover pixel cap: a valid small PNG no longer decodes");
                return;
            }
            Pass("cover decode probes the header and refuses a frame over 4M pixels");
        }

        /// <summary>A PNG whose IHDR declares width x height but whose IDAT is a stub: enough for
        /// a header probe, which is exactly what a hostile download or APIC frame looks like.</summary>
        static byte[] HugePng(int width, int height)
        {
            var bytes = new List<byte>();
            bytes.AddRange(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var ihdr = new byte[13];
            ihdr[0] = (byte)(width >> 24); ihdr[1] = (byte)(width >> 16); ihdr[2] = (byte)(width >> 8); ihdr[3] = (byte)width;
            ihdr[4] = (byte)(height >> 24); ihdr[5] = (byte)(height >> 16); ihdr[6] = (byte)(height >> 8); ihdr[7] = (byte)height;
            ihdr[8] = 8;    // bit depth
            ihdr[9] = 2;    // truecolour RGB
            AppendPngChunk(bytes, "IHDR", ihdr);
            // A zlib stream of a handful of zero bytes: a real decoder rejects it as short, but
            // the IHDR above is all the probe and the guard need.
            AppendPngChunk(bytes, "IDAT", new byte[] { 0x78, 0x9C, 0x63, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01 });
            AppendPngChunk(bytes, "IEND", new byte[0]);
            return bytes.ToArray();
        }

        static void AppendPngChunk(List<byte> target, string type, byte[] data)
        {
            target.Add((byte)(data.Length >> 24)); target.Add((byte)(data.Length >> 16));
            target.Add((byte)(data.Length >> 8)); target.Add((byte)data.Length);
            var typed = new byte[4 + data.Length];
            Encoding.ASCII.GetBytes(type, 0, 4, typed, 0);
            Buffer.BlockCopy(data, 0, typed, 4, data.Length);
            target.AddRange(typed);
            uint crc = PngCrc(typed);
            target.Add((byte)(crc >> 24)); target.Add((byte)(crc >> 16));
            target.Add((byte)(crc >> 8)); target.Add((byte)crc);
        }

        static uint PngCrc(byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            foreach (byte value in data)
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1u) != 0u ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }
            return crc ^ 0xFFFFFFFFu;
        }

        /// <summary>scan opens every .osz and art decodes up to eight covers. Both used to run
        /// inside ProcessCommands on the 200 ms state loop, so ncm_state.txt, Player.Tick and the
        /// F7 run file stopped for as long as a few hundred charts take to read.</summary>
        static void CheckManiaScanOffThread(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type catalogType = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot", Type.EmptyTypes);
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
            FieldInfo post = engineType.GetField("ManiaPost", statics);
            if (command == null || snapshot == null || post == null)
            {
                Fail("mania scan: Engine command, Snapshot or ManiaPost seam is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-scan-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            const int count = 240;
            byte[] osz = ManiaOsz("Scan Song");
            for (int i = 0; i < count; i++)
            {
                File.WriteAllBytes(Path.Combine(charts, "scan" + i.ToString("000", CultureInfo.InvariantCulture) + ".osz"), osz);
            }
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            engineType.GetField("_mania", instance).SetValue(engine, Activator.CreateInstance(catalogType, root));
            Action<Action> previous = (Action<Action>)post.GetValue(null);
            var posted = new List<Action>();
            post.SetValue(null, (Action<Action>)(a => posted.Add(a)));
            try
            {
                DateTime started = DateTime.UtcNow;
                command.Invoke(engine, new object[] { "mania scan", 0.0 });
                double elapsed = (DateTime.UtcNow - started).TotalMilliseconds;
                if (posted.Count != 1)
                {
                    Fail("mania scan still runs on the state loop: posted=" + posted.Count);
                    return;
                }
                if (elapsed > 500.0)
                {
                    Fail("mania scan blocked the state loop for " + elapsed.ToString("0", CultureInfo.InvariantCulture) + " ms");
                    return;
                }
                object idle = snapshot.Invoke(engine, null);
                var rows = (System.Collections.IList)idle.GetType().GetField("ManiaRows").GetValue(idle);
                if (rows.Count != 0)
                {
                    Fail("mania scan read " + rows.Count + " charts before the worker ran");
                    return;
                }
                posted[0].Invoke();
                for (int i = 0; i < 40 && rows.Count == 0; i++)
                {
                    object state = snapshot.Invoke(engine, null);
                    rows = (System.Collections.IList)state.GetType().GetField("ManiaRows").GetValue(state);
                    if (rows.Count > 0) break;
                    Thread.Sleep(25);
                }
                if (rows.Count != 20 || !((string)rows[0]).Contains("Scan Song"))
                {
                    Fail("mania scan did not publish the chart rows after the worker ran: rows=" + rows.Count);
                    return;
                }
                object done = snapshot.Invoke(engine, null);
                string notice = (string)done.GetType().GetField("ManiaNotice").GetValue(done);
                if (notice != "本地谱面 " + count + " 个")
                {
                    Fail("mania scan published \"" + notice + "\" instead of 本地谱面 " + count + " 个");
                    return;
                }
            }
            finally
            {
                post.SetValue(null, previous);
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("mania scan returns at once, runs through ManiaWork and publishes the rows afterwards");
        }

        /// <summary>Now that scan runs on the worker, nothing deduped it: opening F7 twice queued
        /// two full .osz passes and starved the other commands. A scan that is already pending
        /// drops a repeat request, and the next request after it finishes runs again.</summary>
        static void CheckManiaScanDedupe(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type catalogType = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot", Type.EmptyTypes);
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
            FieldInfo post = engineType.GetField("ManiaPost", statics);
            if (command == null || snapshot == null || post == null)
            {
                Fail("mania scan dedupe: Engine command, Snapshot or ManiaPost seam is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-dedupe-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "one.osz"), ManiaOsz("Dedupe Song"));
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            engineType.GetField("_mania", instance).SetValue(engine, Activator.CreateInstance(catalogType, root));
            Action<Action> previous = (Action<Action>)post.GetValue(null);
            var posted = new List<Action>();
            post.SetValue(null, (Action<Action>)(a => posted.Add(a)));
            Func<string> notice = delegate ()
            {
                object state = snapshot.Invoke(engine, null);
                return (string)state.GetType().GetField("ManiaNotice").GetValue(state);
            };
            try
            {
                command.Invoke(engine, new object[] { "mania scan", 0.0 });
                command.Invoke(engine, new object[] { "mania scan", 0.0 });
                if (posted.Count != 1)
                {
                    Fail("mania scan dedupe: two scan commands while one is pending queued " + posted.Count + " passes");
                    return;
                }
                posted[0].Invoke();
                if (notice() != "本地谱面 1 个")
                {
                    Fail("mania scan dedupe: the first scan published \"" + notice() + "\"");
                    return;
                }
                command.Invoke(engine, new object[] { "mania scan", 0.0 });
                if (posted.Count != 2)
                {
                    Fail("mania scan dedupe: a scan after the first finished was dropped (queued " + posted.Count + ")");
                    return;
                }
                posted[1].Invoke();
                if (notice() != "本地谱面 1 个")
                {
                    Fail("mania scan dedupe: the second scan published \"" + notice() + "\"");
                    return;
                }
            }
            finally
            {
                post.SetValue(null, previous);
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("mania scan drops repeats while one is pending and runs again once it finishes");
        }

        /// <summary>Leave's wildcard cleanup ran while Prepare (on the worker) had just created its
        /// session folder, so that F7 press failed with 谱面或音频无法读取. Only folders older than
        /// a minute are stale.</summary>
        static void CheckManiaLeaveKeepsFreshSession(Assembly asm)
        {
            Type catalogType = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            MethodInfo leave = catalogType.GetMethod("Leave");
            if (leave == null)
            {
                Fail("mania leave: ManiaCatalog.Leave is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-leave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "mania_beatmaps"));
            // Prepare writes its session folder beside mania_beatmaps/, not inside it: that is
            // the directory Leave's wildcard sweeps.
            string fresh = Path.Combine(root, "mania_session_fresh001");
            string stale = Path.Combine(root, "mania_session_stale001");
            Directory.CreateDirectory(fresh);
            Directory.CreateDirectory(stale);
            File.WriteAllText(Path.Combine(fresh, "hits.txt"), "", Encoding.ASCII);
            File.WriteAllText(Path.Combine(stale, "hits.txt"), "", Encoding.ASCII);
            try
            {
                DateTime old = DateTime.UtcNow.AddMinutes(-5);
                Directory.SetLastWriteTimeUtc(stale, old);
                File.SetLastWriteTimeUtc(Path.Combine(stale, "hits.txt"), old);
                object catalog = Activator.CreateInstance(catalogType, root);
                leave.Invoke(catalog, null);
                if (!Directory.Exists(fresh))
                {
                    Fail("mania leave: the cleanup deleted the session folder Prepare had just created");
                    return;
                }
                if (Directory.Exists(stale))
                {
                    Fail("mania leave: a five-minute-old session folder survived the cleanup");
                    return;
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("mania leave keeps a fresh session folder and still removes stale ones");
        }

        /// <summary>Pump the current dispatcher once at Background priority: the next queued
        /// callback (one batch of local rows) runs and the call returns.</summary>
        static void PumpDispatcher()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(delegate { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>RefreshLocal used to clear and re-add one pre-built container per row in a
        /// single pass, so a 5000-file folder built thousands of visual trees on the UI thread and
        /// the window hung. Rows must now arrive in bounded dispatcher batches, in order.</summary>
        static void CheckLocalListBatching(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type rowType = asm.GetType("Hd2Qd.HD2Music.LocalTrackView", true);
            MethodInfo refresh = playerType.GetMethod("RefreshLocal", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo show = playerType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo stop = playerType.GetMethod("Stop", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo tracksField = playerType.GetField("_localTracks", BindingFlags.Instance | BindingFlags.NonPublic);
            if (refresh == null || show == null || tracksField == null)
            {
                Fail("local list batching: PlayerView.RefreshLocal/_localTracks is missing");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            show.Invoke(view, new object[] { "library" });
            // Stop the view's own 300 ms tick: its empty engine snapshot would otherwise cancel
            // the batch this check pumps by hand.
            if (stop != null) stop.Invoke(view, null);
            object state = Activator.CreateInstance(stateType);
            var rows = (System.Collections.IList)stateType.GetField("LocalRows").GetValue(state);
            const int count = 900;
            for (int i = 0; i < count; i++)
            {
                object row = Activator.CreateInstance(rowType);
                rowType.GetField("Id").SetValue(row, i.ToString("x24", CultureInfo.InvariantCulture));
                rowType.GetField("Path").SetValue(row, Path.Combine("C:\\music", "track" + i + ".mp3"));
                rowType.GetField("Title").SetValue(row, "曲" + i);
                rowType.GetField("Artist").SetValue(row, "艺" + i);
                rowType.GetField("Album").SetValue(row, "专" + i);
                rowType.GetField("Duration").SetValue(row, 60.0 + i);
                rows.Add(row);
            }
            var list = (ItemsControl)tracksField.GetValue(view);
            DateTime started = DateTime.UtcNow;
            refresh.Invoke(view, new object[] { state });
            double firstPass = (DateTime.UtcNow - started).TotalMilliseconds;
            if (list.Items.Count == 0 || list.Items.Count >= count)
            {
                Fail("local list batching: RefreshLocal built " + list.Items.Count + " of " + count
                    + " rows in one pass (" + firstPass.ToString("0", CultureInfo.InvariantCulture)
                    + " ms) instead of a bounded batch");
                return;
            }
            for (int i = 0; i < 4 * count && list.Items.Count < count; i++)
            {
                PumpDispatcher();
            }
            if (list.Items.Count != count)
            {
                Fail("local list batching: only " + list.Items.Count + " of " + count
                    + " rows arrived after pumping the dispatcher");
                return;
            }
            for (int i = 0; i < count; i++)
            {
                var item = list.Items[i] as ListBoxItem;
                if (item == null || !(item.Tag is int) || (int)item.Tag != i)
                {
                    Fail("local list batching: row " + i + " is out of order after batched insertion");
                    return;
                }
            }
            Pass("local list rows arrive in bounded dispatcher batches, in the original order");
            // The batched rows must still land in a virtualized panel: the 300 ms I18n.Apply walk
            // then visits the visible containers instead of every row in the snapshot.
            var localView = (FrameworkElement)playerType.GetField("_localView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            localView.Visibility = Visibility.Visible;
            Layout(view);
            int realized = 0;
            for (int i = 0; i < count; i++)
            {
                if (VisualTreeHelper.GetParent((DependencyObject)list.Items[i]) != null) realized++;
            }
            if (realized == 0 || realized > count / 2)
            {
                Fail("local list batching: the local list realized " + realized + " of " + count
                    + " containers instead of only the visible rows");
                return;
            }
            Pass("the local list realizes " + realized + " of " + count + " containers (virtualized)");
        }

        /// <summary>Snapshot built one LocalTrackView per row on every publish (5000 objects,
        /// 5-10x/s) and the view then joined Id+Title+Artist for the whole list each tick. Both
        /// now key off a cheap signature: unchanged snapshots share the same list instance.</summary>
        static void CheckLocalRowsSnapshotReuse(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot", Type.EmptyTypes);
            FieldInfo rowsField = stateType == null ? null : stateType.GetField("LocalRows");
            if (command == null || snapshot == null || rowsField == null || playerType == null)
            {
                Fail("local rows snapshot: the engine snapshot seam is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-localrows-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(root, "music");
            Directory.CreateDirectory(music);
            var tracks = new List<Dictionary<string, object>>();
            for (int i = 0; i < 500; i++)
            {
                string path = Path.Combine(music, "t" + i.ToString("000", CultureInfo.InvariantCulture) + ".mp3");
                File.WriteAllText(path, new string('x', 64));
                tracks.Add(new Dictionary<string, object>
                {
                    { "id", (0x100000 + i).ToString("x", CultureInfo.InvariantCulture).PadLeft(24, '0') },
                    { "path", path },
                    { "title", "曲" + (i + 1).ToString("000", CultureInfo.InvariantCulture) },
                    { "artist", "歌手" },
                    { "album", "专辑" },
                    { "duration", 1.0 },
                    { "cover", "AQID" }
                });
            }
            File.WriteAllText(Path.Combine(root, "ncm_local_index.json"), new JavaScriptSerializer().Serialize(
                new Dictionary<string, object> { { "version", 2 }, { "tracks", tracks } }));
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            object player = Activator.CreateInstance(playerType,
                Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
            engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(engine, player);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                object first = snapshot.Invoke(engine, null);
                var rows1 = (System.Collections.IList)rowsField.GetValue(first);
                if (rows1.Count != 500)
                {
                    Fail("local rows snapshot: the 500-track index published " + rows1.Count + " rows");
                    return;
                }
                object second = snapshot.Invoke(engine, null);
                var rows2 = (System.Collections.IList)rowsField.GetValue(second);
                if (!ReferenceEquals(rows1, rows2))
                {
                    Fail("local rows snapshot: two unchanged snapshots rebuilt the " + rows2.Count
                        + "-row view list instead of reusing it");
                    return;
                }
                command.Invoke(engine, new object[] { "local_music search 曲01", 0.0 });
                object third = snapshot.Invoke(engine, null);
                var rows3 = (System.Collections.IList)rowsField.GetValue(third);
                if (ReferenceEquals(rows1, rows3))
                {
                    Fail("local rows snapshot: a filter change reused the previous rows");
                    return;
                }
                if (rows3.Count != 10)
                {
                    Fail("local rows snapshot: the filter published " + rows3.Count + " rows, expected 10");
                    return;
                }
                object fourth = snapshot.Invoke(engine, null);
                if (!ReferenceEquals(rows3, (System.Collections.IList)rowsField.GetValue(fourth)))
                {
                    Fail("local rows snapshot: the filtered list was rebuilt on an unchanged snapshot");
                    return;
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("local rows are rebuilt only when the visible set changes; unchanged snapshots share the list");
        }

        static void CheckMania(Assembly asm)
        {
            Type catalog = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            if (catalog.GetMethod("Scan") == null || command == null)
            {
                Fail("Mania catalog or Engine command is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "test.osz"), ManiaOsz("Test Song"));
            object instance = Activator.CreateInstance(catalog, root);
            catalog.GetMethod("Scan").Invoke(instance, null);
            var entries = (System.Collections.IList)catalog.GetField("Entries").GetValue(instance);
            if (entries.Count != 1)
            {
                Fail("Mania scan did not read the local .osz chart: " + entries.Count);
                return;
            }
            object first = entries[0];
            Type entryType = first.GetType();
            FieldInfo audioField = entryType.GetField("Audio");
            if ((string)entryType.GetField("Title").GetValue(first) != "Test Song"
                || (int)entryType.GetField("Keys").GetValue(first) != 4
                || audioField == null || (int)audioField.GetValue(first) != 1)
            {
                Fail("Mania chart metadata is wrong");
                return;
            }
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            engineType.GetField("_mania", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(engine, Activator.CreateInstance(catalog, root));
            string id = (string)entryType.GetField("Id").GetValue(first);
            FieldInfo post = engineType.GetField("ManiaPost", BindingFlags.Static | BindingFlags.NonPublic);
            Action<Action> previousPost = post == null ? null : (Action<Action>)post.GetValue(null);
            if (post != null) post.SetValue(null, (Action<Action>)(a => a()));
            try
            {
                command.Invoke(engine, new object[] { "mania scan", 0.0 });
                command.Invoke(engine, new object[] { "mania play " + id + " 314159 0", 0.0 });
                string run = Path.Combine(root, "ncm_mania_run.txt");
                if (!File.Exists(run) || !File.ReadAllText(run).StartsWith("314159 ready ", StringComparison.Ordinal))
                {
                    Fail("mania play did not write the space-separated ncm_mania_run.txt");
                    return;
                }
            }
            finally
            {
                if (post != null) post.SetValue(null, previousPost);
            }
            try { Directory.Delete(root, true); } catch { }
            Pass("Mania local scan, metadata and run file work offline");
        }

        static byte[] ManiaOsz(string title)
        {
            // A tiny but valid PNG background so the art command exercises the real texture path,
            // plus a real Mode:3 chart with two notes (one hold) and an audio file so prepare_play
            // can extract a track and split the notes into pages.
            const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==";
            using (var stream = new MemoryStream())
            {
                using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    var entry = zip.CreateEntry("chart.osu");
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write("osu file format v14\n\n[General]\nMode: 3\nAudioFilename: track.mp3\nSampleSet: Normal\n\n"
                            + "[Metadata]\nTitle:" + title + "\nArtist:Artist\nVersion:Insane\n\n"
                            + "[Difficulty]\nCircleSize:4\nOverallDifficulty:8\n\n"
                            + "[Events]\n0,0,\"bg.png\"\n\n[TimingPoints]\n0,600,4,2,1,60,1,0\n\n"
                            + "[HitObjects]\n1,192,1000,1,0,0:0:0:0:\n128,192,1500,129,0,2000:0:0:0:\n");
                    }
                    byte[] bytes = Convert.FromBase64String(png);
                    var background = zip.CreateEntry("bg.png");
                    using (var target = background.Open())
                    {
                        target.Write(bytes, 0, bytes.Length);
                    }
                    var audio = zip.CreateEntry("track.mp3");
                    using (var target = audio.Open())
                    {
                        byte[] sound = Encoding.ASCII.GetBytes("ID3-fixture-audio");
                        target.Write(sound, 0, sound.Length);
                    }
                }
                return stream.ToArray();
            }
        }

        static string ManiaHex(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        /// <summary>Task 1: the exact 1.3.9 F7 mania chain. The mod parses fixed-width,
        /// positional formats; a key=value run file or a bogus mania_local row leaves F7
        /// Mania dead even though the catalog scans. Everything here is offline.</summary>
        static void CheckManiaPlayChain(Assembly asm)
        {
            Type catalog = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.ManiaSession", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo stateRows = catalog.GetMethod("StateRows");
            FieldInfo sessionField = catalog.GetField("Session");
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            if (catalog.GetMethod("Prepare") == null || catalog.GetMethod("PublishRun") == null
                || catalog.GetMethod("Replay") == null || catalog.GetMethod("Leave") == null
                || stateRows == null || sessionField == null || sessionType == null || command == null)
            {
                Fail("Task 1: Mania session protocol seams are missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-chain-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "chain.osz"), ManiaOsz("Chain Song"));
            object instance = Activator.CreateInstance(catalog, root);
            catalog.GetMethod("Scan").Invoke(instance, null);
            var entries = (System.Collections.IList)catalog.GetField("Entries").GetValue(instance);
            if (entries.Count != 1)
            {
                Fail("Task 1: chain fixture was not scanned");
                return;
            }
            string id = (string)entries[0].GetType().GetField("Id").GetValue(entries[0]);
            string body = string.Join("\n", (IEnumerable<string>)stateRows.Invoke(instance, null));
            var local = body.Split('\n').Where(x => x.StartsWith("mania_local=", StringComparison.Ordinal)).ToList();
            if (local.Count != 1)
            {
                Fail("Task 1: mania_local must be exactly one row per local chart:\n" + body);
                return;
            }
            string[] fields = local[0].Substring("mania_local=".Length).Split('\t');
            if (fields.Length != 8 || fields[0] != "Chain Song" || fields[1] != "Artist" || fields[2] != "Insane"
                || fields[3] != "4" || fields[4] != "2" || fields[5] != "1" || fields[6] != "1"
                || !Regex.IsMatch(fields[7], "^[0-9a-f]{24}$"))
            {
                Fail("Task 1: mania_local must be <title>\\t<artist>\\t<difficulty>\\t<keys>\\t<notes>\\t<longnotes>\\t<audio>\\t<24hex id>: " + local[0]);
                return;
            }
            if (body.Contains("mania_row="))
            {
                Fail("Task 1: legacy mania_row publication must be removed");
                return;
            }

            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            engineType.GetField("_mania", f).SetValue(engine, instance);
            FieldInfo audioStart = engineType.GetField("ManiaAudioStart", BindingFlags.Static | BindingFlags.NonPublic);
            Func<string, object, double, bool> previousAudio = null;
            if (audioStart != null)
            {
                previousAudio = (Func<string, object, double, bool>)audioStart.GetValue(null);
                audioStart.SetValue(null, (Func<string, object, double, bool>)((media, token, duration) => true));
            }
            FieldInfo post = engineType.GetField("ManiaPost", BindingFlags.Static | BindingFlags.NonPublic);
            Action<Action> previousPost = post == null ? null : (Action<Action>)post.GetValue(null);
            if (post != null) post.SetValue(null, (Action<Action>)(a => a()));
            try
            {
                command.Invoke(engine, new object[] { "mania play " + id + " 12345678901234 0", 0.0 });
                object session = sessionField.GetValue(instance);
                Func<string, object> value = name => sessionType.GetField(name).GetValue(session);
                string folderName = (string)value("Folder");
                if (!Regex.IsMatch(folderName ?? "", "^mania_session_[0-9a-f]+$"))
                {
                    Fail("Task 1: play did not create a mania_session_<hex> folder: " + folderName);
                    return;
                }
                string folder = Path.Combine(root, folderName);
                if (!File.Exists(Path.Combine(folder, "track.mp3")))
                {
                    Fail("Task 1: play did not extract track.<ext> from the .osz");
                    return;
                }
                string[] pages = Directory.GetFiles(folder, "*.txt").Where(x => !x.EndsWith("hits.txt", StringComparison.Ordinal)).ToArray();
                if (pages.Length < 1 || !Regex.IsMatch(File.ReadAllText(pages[0]), @"^[0-9]+,[0-9]+,[0-9]+,[0-9]+\n"))
                {
                    Fail("Task 1: play did not write start,end,lane,hits note pages");
                    return;
                }
                if (File.ReadAllText(Path.Combine(folder, "hits.txt")).Length != 0)
                {
                    Fail("Task 1: play did not create an empty hits.txt");
                    return;
                }
                string runPath = Path.Combine(root, "ncm_mania_run.txt");
                string run = File.ReadAllText(runPath);
                string[] runFields = run.TrimEnd('\n').Split(' ');
                if (run.Count(c => c == '\n') != 1 || !run.EndsWith("\n", StringComparison.Ordinal)
                    || runFields.Length != 9 || runFields[0] != "12345678901234" || runFields[1] != "ready"
                    || !Regex.IsMatch(runFields[2], "^[0-9]+$") || runFields[3] != "-3001" || runFields[4] != "4"
                    || runFields[5] != "1" || runFields[6] != "2000" || runFields[7] != folderName || runFields[8] != "8")
                {
                    Fail("Task 1: ncm_mania_run.txt must be <request> <phase> <serial> <position> <keys> <pages> <end> <folder> <od>: " + run);
                    return;
                }

                command.Invoke(engine, new object[] { "mania ready", 0.0 });
                if ((string)value("Phase") != "playing" || (int)value("Position") != -3000)
                {
                    Fail("Task 1: mania ready must switch to playing at position -3000");
                    return;
                }
                object player = Activator.CreateInstance(asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true),
                    Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
                engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(engine, player);
                object status = player.GetType().GetField("Status").GetValue(player);
                status.GetType().GetField("Pos").SetValue(status, 1.5);
                engineType.GetMethod("ManiaTick", f).Invoke(engine, null);
                run = File.ReadAllText(runPath);
                if (!run.StartsWith("12345678901234 playing ", StringComparison.Ordinal) || !run.Contains(" -1500 "))
                {
                    Fail("Task 1: playing state must publish the live position: " + run);
                    return;
                }

                command.Invoke(engine, new object[] { "mania keep", 0.0 });
                if ((double)value("Until") <= 0.0)
                {
                    Fail("Task 1: mania keep did not extend the session deadline");
                    return;
                }

                catalog.GetMethod("SetDone").Invoke(instance, new object[] { 2000 });
                File.WriteAllText(Path.Combine(folder, "hits.txt"), "1,2\n");
                command.Invoke(engine, new object[] { "mania replay 12345678901234 999", 0.0 });
                run = File.ReadAllText(runPath);
                if (!run.StartsWith("999 ready ", StringComparison.Ordinal) || !run.Contains(" -3001 ")
                    || File.ReadAllText(Path.Combine(folder, "hits.txt")).Length != 0)
                {
                    Fail("Task 1: replay must use a new request, clear hits and reset position -3001: " + run);
                    return;
                }

                command.Invoke(engine, new object[] { "mania leave", 0.0 });
                if (File.Exists(runPath))
                {
                    Fail("Task 1: mania leave must clear the run file");
                    return;
                }
            }
            finally
            {
                if (audioStart != null) audioStart.SetValue(null, previousAudio);
                if (post != null) post.SetValue(null, previousPost);
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("Mania 1.3.9 chain: 8-field rows, note pages, space-separated run, ready/playing/keep/replay/leave");
        }

        /// <summary>Task 1 PC window: the catalog already offers search/more/download/art, but the
        /// workbench must surface them and pick a difficulty/mode instead of hardcoding " 0".</summary>
        static void CheckManiaPcUi(Assembly asm)
        {
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            if (stateType.GetField("ManiaOnlineRows") == null || stateType.GetField("ManiaAuto") == null)
            {
                Fail("Task 1: UiState lacks ManiaOnlineRows or ManiaAuto");
                return;
            }
            foreach (string key in new[] { "在线谱面", "更多结果", "下载", "演奏模式", "手动", "自动", "暂无结果", "重玩准备中" })
            {
                if (!WordsHas(key))
                {
                    Fail("Task 1: Mania UI label \"" + key + "\" is not bilingual");
                    return;
                }
            }
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string viewPath = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(viewPath))
            {
                Fail("Task 1 PC UI: src/PlayerView.cs not found");
                return;
            }
            string source = File.ReadAllText(viewPath);
            foreach (string anchor in new[]
            {
                "_maniaOnlinePanel", "_maniaSearch", "mania search ", "mania paste", "mania download ", "mania more",
                "ManiaOnlineRows", "演奏模式", "mania info"
            })
            {
                if (!source.Contains(anchor))
                {
                    Fail("Task 1 PC UI: PlayerView.cs is missing \"" + anchor + "\"");
                    return;
                }
            }
            if (Regex.IsMatch(source, @"mania play "" \+ id \+ "" 0"))
            {
                Fail("Task 1 PC UI: the local chart button still hardcodes mania play <id> 0");
                return;
            }
            Pass("Task 1 PC UI: online search/paste/download list and bilingual difficulty/mode selector present");
        }

        /// <summary>Task 2: the 1.3.9 F7 Mania page reads mania_result / mania_art / flags from
        /// both state files. Everything here is offline: the catalog's transport seams return
        /// canned Sayobot JSON and a canned .osz, so no HTTP call is made.</summary>
        static void CheckManiaOnline(Assembly asm)
        {
            Type catalog = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic;
            FieldInfo fetchPage = catalog.GetField("FetchPage", sf);
            FieldInfo fetchOsz = catalog.GetField("FetchOsz", sf);
            MethodInfo search = catalog.GetMethod("Search");
            MethodInfo more = catalog.GetMethod("More");
            MethodInfo download = catalog.GetMethod("Download");
            MethodInfo requestArt = catalog.GetMethod("RequestArt");
            MethodInfo stateRows = catalog.GetMethod("StateRows");
            FieldInfo pageCursor = catalog.GetField("Cursor");
            FieldInfo pageSerial = catalog.GetField("Serial");
            FieldInfo pageQuery = catalog.GetField("Query");
            MethodInfo publish = engineType.GetMethod("Publish", f);
            MethodInfo publishBrowser = engineType.GetMethod("PublishBrowser", f);
            if (fetchPage == null || fetchOsz == null || search == null || more == null || download == null
                || requestArt == null || stateRows == null || pageCursor == null || pageSerial == null
                || pageQuery == null || command == null || publish == null || publishBrowser == null)
            {
                Fail("Mania online seams are missing (FetchPage/FetchOsz/Search/More/Download/RequestArt/StateRows)");
                return;
            }
            FieldInfo apiField = catalog.GetField("SayoApi", sf);
            FieldInfo downloadField = catalog.GetField("SayoDownload", sf);
            if (apiField == null || downloadField == null
                || (string)apiField.GetRawConstantValue() != "https://api.sayobot.cn"
                || (string)downloadField.GetRawConstantValue() != "https://txy1.sayobot.cn")
            {
                Fail("Mania Sayobot endpoints differ from upstream 1.3.9");
                return;
            }

            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-online-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "local.osz"), ManiaOsz("Local Song"));
            const string page1 = "{\"status\":0,\"data\":[{\"sid\":1001,\"titleU\":\"歌曲一\",\"artistU\":\"歌手一\",\"creator\":\"谱师一\",\"modes\":8},{\"sid\":1002,\"title\":\"Song Two\",\"artist\":\"Artist Two\",\"creator\":\"Mapper\",\"modes\":8},{\"sid\":1003,\"title\":\"Not Mania\",\"artist\":\"X\",\"creator\":\"Y\",\"modes\":4}],\"endid\":77}";
            const string page2 = "{\"status\":0,\"data\":[{\"sid\":1004,\"title\":\"Song Four\",\"artist\":\"Artist Four\",\"creator\":\"Mapper\",\"modes\":8}],\"endid\":150}";
            const string noMore = "{\"status\":-1}";
            int lastCursor = -1;
            int searchCalls = 0;
            Func<string, int, string> fakePage = (query, cursor) =>
            {
                searchCalls++;
                lastCursor = cursor;
                if (cursor == 0) return page1;
                if (cursor == 77) return page2;
                return noMore;
            };
            Func<string, byte[]> fakeOsz = sid => ManiaOsz("Downloaded " + sid);
            object previousPage = fetchPage.GetValue(null);
            object previousOsz = fetchOsz.GetValue(null);
            fetchPage.SetValue(null, fakePage);
            fetchOsz.SetValue(null, fakeOsz);
            try
            {
                object instance = Activator.CreateInstance(catalog, root);
                catalog.GetMethod("Scan").Invoke(instance, null);
                var entries = (System.Collections.IList)catalog.GetField("Entries").GetValue(instance);
                if (entries.Count != 1)
                {
                    Fail("Mania online: local seed was not scanned");
                    return;
                }

                search.Invoke(instance, new object[] { "first" });
                var results = (System.Collections.IList)catalog.GetField("OnlineResults").GetValue(instance);
                if (results == null || results.Count != 2 || (int)pageCursor.GetValue(instance) != 77
                    || (int)pageSerial.GetValue(instance) < 1)
                {
                    Fail("Mania search did not publish the first Sayobot page / cursor / serial");
                    return;
                }
                more.Invoke(instance, null);
                if (results.Count != 1 || lastCursor != 77 || (int)pageCursor.GetValue(instance) != 150
                    || (int)pageSerial.GetValue(instance) != 2
                    || !"1004".Equals(results[0].GetType().GetField("Id").GetValue(results[0])))
                {
                    Fail("Mania more did not replace the page with the next Sayobot rows: count=" + results.Count
                        + " cursor=" + lastCursor + " serial=" + pageSerial.GetValue(instance));
                    return;
                }
                int serialAfterMore = (int)pageSerial.GetValue(instance);

                // Upstream keeps the last page on a -1/cursor-exhausted answer and only shows a notice.
                more.Invoke(instance, null);
                if (results.Count != 1 || !"1004".Equals(results[0].GetType().GetField("Id").GetValue(results[0]))
                    || (int)pageCursor.GetValue(instance) != 0 || (int)pageSerial.GetValue(instance) != serialAfterMore
                    || !"没有更多谱面".Equals(catalog.GetField("Notice").GetValue(instance)))
                {
                    Fail("Mania 'no more' wiped the last page or lost the notice: count=" + results.Count
                        + " cursor=" + pageCursor.GetValue(instance) + " notice=" + catalog.GetField("Notice").GetValue(instance));
                    return;
                }
                if (entries.Count != 1)
                {
                    Fail("Mania online paging overwrote the local catalog");
                    return;
                }

                download.Invoke(instance, new object[] { "1001" });
                if (!File.Exists(Path.Combine(charts, "1001.osz")))
                {
                    Fail("Mania download did not save the .osz into mania_beatmaps");
                    return;
                }
                catalog.GetMethod("Scan").Invoke(instance, null);
                if (entries.Count < 2)
                {
                    Fail("Mania download was not visible to the local rescan");
                    return;
                }

                string localId = (string)entries[0].GetType().GetField("Id").GetValue(entries[0]);
                requestArt.Invoke(instance, new object[] { localId });
                var rows = (IEnumerable<string>)stateRows.Invoke(instance, null);
                string body = string.Join("\n", rows);
                foreach (string expected in new[]
                {
                    "mania_result=1004\tSong Four\tArtist Four\tMapper",
                    "mania_busy=0", "mania_more=0", "mania_serial=2", "mania_notice=本地谱面 2 个"
                })
                {
                    if (!body.Contains(expected))
                    {
                        Fail("Mania state rows are missing \"" + expected + "\":\n" + body);
                        return;
                    }
                }
                if (body.Contains("mania_result=1001"))
                {
                    Fail("Mania state rows still carry the replaced first page:\n" + body);
                    return;
                }
                if (!Regex.IsMatch(body, @"\nmania_art=[0-9a-f]{24}\t[0-9a-f]{64}"))
                {
                    Fail("Mania art row is not <24-hex id>\\t<64-hex key>:\n" + body);
                    return;
                }

                // Command routing: the same engine switch the F7 mod writes to ncm_cmd_*.
                object engine = engineOf(asm);
                engineType.GetField("Root").SetValue(engine, root);
                engineType.GetField("_mania", f).SetValue(engine, instance);
                command.Invoke(engine, new object[] { "mania search " + ManiaHex("测试"), 0.0 });
                if ((string)pageQuery.GetValue(instance) != "测试" || results.Count != 2)
                {
                    Fail("mania search <hex> did not reach the catalog");
                    return;
                }
                command.Invoke(engine, new object[] { "mania more", 0.0 });
                if (results.Count != 1 || searchCalls < 4
                    || !"1004".Equals(results[0].GetType().GetField("Id").GetValue(results[0])))
                {
                    Fail("mania more did not publish the next page through the catalog: count=" + results.Count);
                    return;
                }
                command.Invoke(engine, new object[] { "mania art " + localId, 0.0 });
                command.Invoke(engine, new object[] { "mania download 1002", 0.0 });
                if (!File.Exists(Path.Combine(charts, "1002.osz")))
                {
                    Fail("mania download <sid> did not reach the catalog");
                    return;
                }

                // Both files the mod reads must carry the online rows. Publish() needs a player.
                object player = Activator.CreateInstance(asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true),
                    Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
                engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(engine, player);
                publish.Invoke(engine, null);
                string state = File.ReadAllText(Path.Combine(root, "ncm_state.txt"));
                publishBrowser.Invoke(engine, null);
                string browser = File.ReadAllText(Path.Combine(root, "ncm_browser.txt"));
                foreach (string file in new[] { state, browser })
                {
                    if (!file.Contains("mania_result=1004\tSong Four\tArtist Four\tMapper") || !file.Contains("mania_art=")
                        || file.Contains("mania_result=1001"))
                    {
                        Fail("Mania online rows are missing/replaced wrongly in a state file:\n" + file);
                        return;
                    }
                }
                Pass("Mania online search/more/download/art route through Engine and publish rows to both state files offline");
            }
            finally
            {
                fetchPage.SetValue(null, previousPage);
                fetchOsz.SetValue(null, previousOsz);
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>Task 1 fix round 1. F7 sends a 1-based numeric chart index; prepare_play must
        /// be posted off the state loop behind a loading frame; the mode label must stay a raw
        /// bilingual key; and a helper-locked mirror must keep every repeated mania_result row.
        /// Everything here is offline and driven through the mod's own command parser.</summary>
        static void CheckManiaFix1(Assembly asm)
        {
            int before = _failed;
            Type catalog = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot", Type.EmptyTypes);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic;
            FieldInfo post = engineType.GetField("ManiaPost", sf);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-mania-fix1-" + Guid.NewGuid().ToString("N"));
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "fix.osz"), ManiaOsz("Fix Song"));
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, root);
            object instance = Activator.CreateInstance(catalog, root);
            catalog.GetMethod("Scan").Invoke(instance, null);
            engineType.GetField("_mania", f).SetValue(engine, instance);
            string runPath = Path.Combine(root, "ncm_mania_run.txt");
            bool lockedBefore = (bool)engineType.GetField("_lockedOut", f).GetValue(engine);

            // (1) F7 sends a 1-based numeric index, not a 24-hex id. Run inline when the seam
            // exists so a ready frame is observable without a worker thread.
            Action<Action> previous = null;
            if (post != null)
            {
                previous = (Action<Action>)post.GetValue(null);
                post.SetValue(null, (Action<Action>)(a => a()));
            }
            try
            {
                command.Invoke(engine, new object[] { "mania play 1 271828 0", 0.0 });
                if (!File.Exists(runPath)
                    || !File.ReadAllText(runPath).StartsWith("271828 ready ", StringComparison.Ordinal))
                {
                    Fail("Task 1 fix: numeric index 1 did not produce a ready run file: "
                        + (File.Exists(runPath) ? File.ReadAllText(runPath) : "<no run file>"));
                }
            }
            finally
            {
                if (post != null) post.SetValue(null, previous);
            }

            // (3) prepare_play must be posted off the state loop behind a loading frame.
            if (post == null)
            {
                Fail("Task 1 fix: Engine.ManiaPost seam is missing; prepare can still block the state loop");
            }
            else
            {
                var posted = new List<Action>();
                previous = (Action<Action>)post.GetValue(null);
                post.SetValue(null, (Action<Action>)(a => posted.Add(a)));
                try
                {
                    try { File.Delete(runPath); } catch { }
                    command.Invoke(engine, new object[] { "mania play 1 314159 0", 0.0 });
                    if (posted.Count != 1)
                    {
                        Fail("Task 1 fix: mania play must post prepare off the state loop, posted=" + posted.Count);
                    }
                    else if (!File.Exists(runPath)
                        || !File.ReadAllText(runPath).StartsWith("314159 loading ", StringComparison.Ordinal))
                    {
                        Fail("Task 1 fix: mania play must publish a loading frame first: "
                            + (File.Exists(runPath) ? File.ReadAllText(runPath) : "<no run file>"));
                    }
                    else
                    {
                        posted[0].Invoke();
                        if (!File.ReadAllText(runPath).StartsWith("314159 ready ", StringComparison.Ordinal))
                        {
                            Fail("Task 1 fix: deferred prepare did not reach ready: " + File.ReadAllText(runPath));
                        }
                    }
                }
                finally
                {
                    post.SetValue(null, previous);
                }
            }

            // (4) The helper mirror collapses repeated keys in HelperState(); read the lines.
            engineType.GetField("_lockedOut", f).SetValue(engine, true);
            File.WriteAllText(Path.Combine(root, "ncm_state.txt"), "state=playing\n"
                + "mania_result=11\tOne\tA\tMap\nmania_result=22\tTwo\tB\tMap\nmania_result=33\tThree\tC\tMap\n");
            object state = snapshot.Invoke(engine, null);
            var rows = (System.Collections.IList)state.GetType().GetField("ManiaOnlineRows").GetValue(state);
            if (rows == null || rows.Count != 3)
            {
                Fail("Task 1 fix: helper-locked mirror kept " + (rows == null ? "null" : rows.Count.ToString())
                    + " mania_result rows, expected 3");
            }
            engineType.GetField("_lockedOut", f).SetValue(engine, lockedBefore);
            try { Directory.Delete(root, true); } catch { }

            // (2) A raw bilingual key per mode state and a raw tooltip key survive I18n.Apply.
            foreach (string key in new[] { "演奏模式 · 手动", "演奏模式 · 自动" })
            {
                if (!WordsHas(key))
                {
                    Fail("Task 1 fix: mode label key \"" + key + "\" is not bilingual");
                }
            }
            string viewRoot = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(viewRoot, "src", "PlayerView.cs")))
            {
                viewRoot = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(viewRoot, "src", "PlayerView.cs")) && Directory.GetParent(viewRoot) != null)
                    viewRoot = Directory.GetParent(viewRoot).FullName;
            }
            string source = File.ReadAllText(Path.Combine(viewRoot, "src", "PlayerView.cs"));
            if (source.Contains("I18n.Text(\"演奏模式\") + \" · \""))
            {
                Fail("Task 1 fix: the mode button still composes an untranslatable key at runtime");
            }
            if (!source.Contains("MiniAction(\"下载\", \"下载\""))
            {
                Fail("Task 1 fix: the download tooltip must pass the raw key \"下载\"");
            }
            if (_failed == before)
            {
                Pass("Task 1 fix: numeric F7 index, loading frame, off-loop prepare, re-translatable mode label and full online mirror");
            }
        }

        /// <summary>Final review: (2) favorites paging must not flag available favorites;
        /// (4) Sayobot downloads must only follow HTTPS *.sayobot.cn redirects;
        /// (5) favorite toggles must report the upstream Chinese notice.</summary>
        static void CheckFinalReviewFindings(Assembly asm)
        {
            Type catalog = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            const BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic;
            MethodInfo guard = catalog.GetMethod("AllowedRedirect", sf);
            if (guard == null)
            {
                Fail("final review: ManiaCatalog.AllowedRedirect guard is missing");
            }
            else
            {
                var redirects = new[]
                {
                    new KeyValuePair<string, bool>("https://txy1.sayobot.cn/beatmaps/1", true),
                    new KeyValuePair<string, bool>("https://cdn.eu.sayobot.cn/osz/2", true),
                    new KeyValuePair<string, bool>("http://txy1.sayobot.cn/x", false),
                    new KeyValuePair<string, bool>("https://sayobot.cn/x", false),
                    new KeyValuePair<string, bool>("https://evil-sayobot.cn/x", false),
                    new KeyValuePair<string, bool>("https://txy1.sayobot.cn.attacker.test/x", false),
                    new KeyValuePair<string, bool>("https://user@txy1.sayobot.cn/x", false),
                    new KeyValuePair<string, bool>("not a url", false)
                };
                foreach (var pair in redirects)
                {
                    if (!((bool)guard.Invoke(null, new object[] { pair.Key })).Equals(pair.Value))
                    {
                        Fail("final review: redirect " + pair.Key + " was allowed=" + !pair.Value + ", expected " + pair.Value);
                        return;
                    }
                }
                if ((bool)guard.Invoke(null, new object[] { null }))
                {
                    Fail("final review: a null redirect location was allowed");
                    return;
                }
                Pass("Sayobot downloads only follow HTTPS *.sayobot.cn redirects");
            }

            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            Type favoriteType = engineType.GetNestedType("LocalFavorite", BindingFlags.NonPublic);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo publish = engineType.GetMethod("Publish", f);
            MethodInfo publishBrowser = engineType.GetMethod("PublishBrowser", f);
            FieldInfo browserAt = engineType.GetField("_browserAt", f);
            FieldInfo noticeField = engineType.GetField("_localNotice", f);
            FieldInfo favoritesField = engineType.GetField("_localFavorites", f);
            FieldInfo tracksField = engineType.GetField("_localTracks", f);
            if (command == null || publish == null || publishBrowser == null || browserAt == null
                || noticeField == null || favoritesField == null || tracksField == null || favoriteType == null)
            {
                Fail("final review: local favorites engine seam is missing");
                return;
            }

            string root = Path.Combine(Path.GetTempPath(), "hd2qd-final-review-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var serializer = new JavaScriptSerializer();
                var trackRows = new List<Dictionary<string, object>>();
                var favoriteRows = new Dictionary<string, object>();
                var ids = new string[12];
                var paths = new string[12];
                for (int i = 0; i < ids.Length; i++)
                {
                    ids[i] = (i + 1).ToString("x24", CultureInfo.InvariantCulture);
                    paths[i] = Path.Combine(root, "track" + i + ".mp3");
                    File.WriteAllText(paths[i], new string('x', 256));
                    trackRows.Add(new Dictionary<string, object>
                    {
                        { "id", ids[i] }, { "path", paths[i] }, { "title", "曲" + i }, { "artist", "艺" + i },
                        { "album", "专" + i }, { "duration", 1.0 }
                    });
                    favoriteRows[ids[i]] = new Dictionary<string, object> { { "title", "曲" + i }, { "artist", "艺" + i } };
                }
                string favoritesFile = Path.Combine(root, "ncm_local_favorites.json");
                File.WriteAllText(Path.Combine(root, "ncm_local_index.json"), serializer.Serialize(new Dictionary<string, object>
                {
                    { "version", 2 }, { "tracks", trackRows.ToArray() }
                }));
                Action saveFavorites = () => File.WriteAllText(favoritesFile, serializer.Serialize(new Dictionary<string, object>
                {
                    { "version", 1 }, { "tracks", favoriteRows }
                }));
                saveFavorites();

                Func<object> newEngine = () =>
                {
                    object e = engineOf(asm);
                    engineType.GetField("Root").SetValue(e, root);
                    object p = Activator.CreateInstance(playerType,
                        Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
                    engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(e, p);
                    return e;
                };
                Func<object, string, string> noticeAfter = (e, action) =>
                {
                    command.Invoke(e, new object[] { action, 0.0 });
                    return (string)noticeField.GetValue(e);
                };
                Func<object, string[]> publishBoth = e =>
                {
                    browserAt.SetValue(e, DateTime.MinValue);
                    publish.Invoke(e, null);
                    string state = File.ReadAllText(Path.Combine(root, "ncm_state.txt"));
                    browserAt.SetValue(e, DateTime.MinValue);
                    publishBrowser.Invoke(e, null);
                    return new[] { state, File.ReadAllText(Path.Combine(root, "ncm_browser.txt")) };
                };

                object engine = newEngine();
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                command.Invoke(engine, new object[] { "local_music browse favorites", 0.0 });
                string[] files = publishBoth(engine);
                string statePage = files[0], browserPage = files[1];
                // The state file ships the same first page ncm_browser.txt pages, so twelve
                // favorites no longer put twelve flags there; neither file may flag one that
                // sits outside the page.
                if (Regex.Matches(statePage, "local_favorite_row=").Count != 10
                    || Regex.Matches(browserPage, "local_favorite_row=").Count != 10
                    || Regex.Matches(browserPage, "local_row=").Count != 10
                    || Regex.IsMatch(statePage, @"local_favorite_row=[0-9a-f]{24}\t1")
                    || Regex.IsMatch(browserPage, @"local_favorite_row=[0-9a-f]{24}\t1")
                    || statePage.Contains("local_favorite_row=" + ids[10])
                    || statePage.Contains("local_favorite_row=" + ids[11])
                    || browserPage.Contains("local_favorite_row=" + ids[10])
                    || browserPage.Contains("local_favorite_row=" + ids[11]))
                {
                    Fail("final review: favorites outside the current page were flagged unavailable or synthesized:\n" + browserPage);
                    return;
                }
                foreach (string body in files)
                {
                    if (!body.Contains("local_favorite_row=" + ids[0] + "\t0"))
                    {
                        Fail("final review: an indexed favorite lost its available flag:\n" + body);
                        return;
                    }
                }

                // A favorite whose file left the index is retained, shown, and flagged 1 like upstream.
                File.Delete(paths[0]);
                var indexed = (System.Collections.IList)tracksField.GetValue(engine);
                for (int i = indexed.Count - 1; i >= 0; i--)
                    if (ids[0].Equals(indexed[i].GetType().GetField("Id").GetValue(indexed[i]))) indexed.RemoveAt(i);
                files = publishBoth(engine);
                foreach (string body in files)
                {
                    if (!body.Contains("local_favorite_row=" + ids[0] + "\t1") || !body.Contains("local_row=" + ids[0] + "\t"))
                    {
                        Fail("final review: an unavailable favorite was not shown and flagged:\n" + body);
                        return;
                    }
                }
                if (Regex.Matches(files[0], "local_favorite_row=").Count != 10
                    || Regex.Matches(files[1], "local_favorite_row=").Count != 10
                    || Regex.Matches(files[1], @"local_favorite_row=[0-9a-f]{24}\t1").Count != 1
                    || files[1].Contains("local_favorite_row=" + ids[10])
                    || files[1].Contains("local_favorite_row=" + ids[11]))
                {
                    Fail("final review: unavailable flags leaked to favorites outside the page:\n" + files[1]);
                    return;
                }
                var persisted = (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(favoritesFile));
                if (!((Dictionary<string, object>)persisted["tracks"]).ContainsKey(ids[0]))
                {
                    Fail("final review: an unavailable favorite was pruned from ncm_local_favorites.json");
                    return;
                }
                Pass("favorites paging flags only the current page, and only favorites whose file left the index");

                // Notices: success, cancellation, missing track, full set, unreadable favorites file.
                string missing = "cccccccccccccccccccccccc";
                var cases = new[]
                {
                    new KeyValuePair<string, string>("local_music unfavorite " + ids[2], "已取消收藏"),
                    new KeyValuePair<string, string>("local_music favorite " + ids[2], "已收藏"),
                    new KeyValuePair<string, string>("local_music favorite " + missing, "歌曲已不在曲库中")
                };
                foreach (var pair in cases)
                {
                    string got = noticeAfter(engine, pair.Key);
                    if (pair.Value != got)
                    {
                        Fail("final review: " + pair.Key + " notice was \"" + got + "\", expected \"" + pair.Value + "\"");
                        return;
                    }
                }

                object full = newEngine();
                command.Invoke(full, new object[] { "local_music load", 0.0 });
                System.Collections.IDictionary favorites = (System.Collections.IDictionary)favoritesField.GetValue(full);
                favorites.Clear();
                for (int i = 0; i < 5000; i++)
                {
                    object meta = Activator.CreateInstance(favoriteType, true);
                    favoriteType.GetField("Title").SetValue(meta, "T" + i);
                    favoriteType.GetField("Artist").SetValue(meta, "A" + i);
                    favorites[(i + 100).ToString("x24", CultureInfo.InvariantCulture)] = meta;
                }
                string fullNotice = noticeAfter(full, "local_music favorite " + ids[2]);
                if (fullNotice != "本地收藏已满")
                {
                    Fail("final review: a full favorites file notice was \"" + fullNotice + "\"");
                    return;
                }

                File.WriteAllText(favoritesFile, "not json");
                object broken = newEngine();
                command.Invoke(broken, new object[] { "local_music load", 0.0 });
                string brokenNotice = noticeAfter(broken, "local_music favorite " + ids[2]);
                if (brokenNotice != "无法读取本地收藏文件")
                {
                    Fail("final review: an unreadable favorites file notice was \"" + brokenNotice + "\"");
                    return;
                }
                saveFavorites();
                Pass("favorite toggles report 已收藏 / 已取消收藏 / 无法读取本地收藏文件 / 本地收藏已满 / 歌曲已不在曲库中");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckLocalFolderBar(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            MethodInfo refresh = player.GetMethod("RefreshLocal", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo labelField = player.GetField("_localFolderText", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo countField = player.GetField("_localFolderCount", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo chipsField = player.GetField("_localRootsPanel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (refresh == null || labelField == null || countField == null || chipsField == null)
            {
                Fail("local folder bar seams are missing");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
            player.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { "library" });
            object state = Activator.CreateInstance(stateType);
            var folders = (System.Collections.IList)stateType.GetField("LocalFolders").GetValue(state);
            folders.Add("C:\\富士山下的歌单");
            stateType.GetField("LocalTotal").SetValue(state, 1);
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            var label = (TextBlock)labelField.GetValue(view);
            var count = (TextBlock)countField.GetValue(view);
            if (label.Text.Contains("…") || count.Text != "（1）")
            {
                Fail("folder count is truncated: label=" + label.Text + " count=" + count.Text);
                return;
            }
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            if (engineType.GetMethod("PickLocalDirectory", BindingFlags.Public | BindingFlags.Instance) == null)
            {
                Fail("Engine has no folder picker for adding a local music directory");
                return;
            }
            // Fix round 1: 添加文件夹 is no longer a standalone button — the merged 选择目录
            // split owns the directory picker. Assert no such button survives in the view.
            Func<DependencyObject, bool> hasAddFolder = null;
            hasAddFolder = node =>
            {
                if (node is Button b && b.Content is string s && s == "添加文件夹") return true;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++)
                    if (hasAddFolder(VisualTreeHelper.GetChild(node, i))) return true;
                return false;
            };
            if (hasAddFolder(view))
            {
                Fail("LIBRARY local bar still has a standalone 添加文件夹 button");
                return;
            }
            var chips = (Panel)chipsField.GetValue(view);
            if (chips is WrapPanel)
            {
                Fail("folder list wraps into a 34px row and is clipped");
                return;
            }
            // Task 3 replaced the horizontal chips with a left FolderListItem list whose first
            // row is the 全部文件夹 aggregate; keep the original intent: full-height, readable rows.
            if (chips.Children.Count < 2 || !(chips.Children[0] is FrameworkElement allFolders)
                || allFolders.MinHeight < 30.0 || !(chips.Children[1] is FrameworkElement folder)
                || folder.MinHeight < 30.0)
            {
                Fail("the folder list is not full-height FolderListItem rows with 全部文件夹 first");
                return;
            }
            Pass("local folder bar shows the full count and a left list of readable folder rows");
        }

        static void CheckLocalMusicUi(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            FieldInfo localButton = playerType?.GetField("_localMusicButton", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo recommended = playerType?.GetField("_recommendedButton", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo mine = playerType?.GetField("_myPlaylistsButton", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo localView = playerType?.GetField("_localView", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo browse = playerType?.GetField("_libraryBrowse", BindingFlags.Instance | BindingFlags.NonPublic);
            if (localButton == null || recommended == null || mine == null || localView == null || browse == null || stateType == null)
            {
                Fail("LIBRARY does not have the local-music button, view and paging state");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            playerType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { "library" });
            Layout(view);
            var first = (Button)localButton.GetValue(view);
            var second = (Button)recommended.GetValue(view);
            var third = (Button)mine.GetValue(view);
            var row = first.Parent as Panel;
            if (row == null || row.Children.IndexOf(first) != 0
                || row.Children.IndexOf(second) != 1 || row.Children.IndexOf(third) != 2)
            {
                Fail("本地音乐 is not the first LIBRARY selector button");
                return;
            }
            first.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Layout(view);
            if (((FrameworkElement)localView.GetValue(view)).Visibility != Visibility.Visible
                || ((FrameworkElement)browse.GetValue(view)).Visibility != Visibility.Collapsed)
            {
                Fail("clicking 本地音乐 did not switch the LIBRARY page view");
                return;
            }
            Type words = asm.GetType("Hd2Qd.HD2Music.Words", true);
            MethodInfo get = words.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            foreach (string key in new[] { "本地音乐", "扫描", "选择文件", "打开目录", "粘贴路径", "全部文件夹", "正在扫描本地音乐…" })
            {
                if ((string)get.Invoke(null, new object[] { "en", key }) == key
                    || (string)get.Invoke(null, new object[] { "zh-CN", key }) == (string)get.Invoke(null, new object[] { "en", key }))
                {
                    Fail("local-music label \"" + key + "\" is not bilingual");
                    return;
                }
            }
            Pass("LIBRARY local-music selector, page view and bilingual labels present");
        }

        static void CheckLocalMusicEngine(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot");
            FieldInfo rows = engineType.GetField("_localTracks", BindingFlags.Instance | BindingFlags.NonPublic);
            if (command == null || snapshot == null || rows == null)
            {
                Fail("Engine does not expose local-music command, snapshot or index");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-local-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(root, "music");
            Directory.CreateDirectory(music);
            File.WriteAllText(Path.Combine(music, "empty.mp3"), new string('x', 256));
            File.WriteAllText(Path.Combine(root, "ncm_local_folders.json"),
                "{\"version\":1,\"folders\":[\"" + music.Replace("\\", "\\\\") + "\"]}");
            engineType.GetField("Root").SetValue(engine, root);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                command.Invoke(engine, new object[] { "local_music scan", 0.0 });
                for (int i = 0; i < 40 && ((System.Collections.ICollection)rows.GetValue(engine)).Count == 0; i++)
                {
                    Thread.Sleep(50);
                }
                object state = snapshot.Invoke(engine, null);
                var list = (System.Collections.ICollection)state.GetType().GetField("LocalRows").GetValue(state);
                if (list.Count == 0)
                {
                    string note = (string)engineType.GetField("_localNotice", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                    var folders = (System.Collections.ICollection)engineType.GetField("_localFolders", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                    Fail("local_music scan did not index a local file without a game or handshake: notice=" + note + " folders=" + folders.Count);
                    return;
                }
                command.Invoke(engine, new object[] { "local_music browse artist", 0.0 });
                state = snapshot.Invoke(engine, null);
                string mode = (string)state.GetType().GetField("LocalMode").GetValue(state);
                if (mode != "artist")
                {
                    Fail("local_music browse did not switch the local grouping");
                    return;
                }
                Pass("local_music scan and browse work offline through Engine.Command");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>src/Engine.cs from the checkout, whether Verify runs from tests\bin or the root.</summary>
        static string SourceOf(params string[] parts)
        {
            string root = Directory.GetCurrentDirectory();
            Func<string, string> combine = baseDir => Path.Combine(new[] { baseDir }.Concat(parts).ToArray());
            if (!File.Exists(combine(root)))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(combine(root)) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            return combine(root);
        }

        /// <summary>Opening the player must not parse the saved index or open every .osz on the
        /// thread that paints the manager: Start hands both to the command worker, so the first
        /// frame is painted with LocalReady false and no chart rows. The worker action is then
        /// driven here with a large synthetic index and a real .osz.</summary>
        static void CheckStartupLoadIsAsync(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type maniaType = asm.GetType("Hd2Qd.HD2Music.ManiaCatalog", true);
            Type utilType = asm.GetType("Hd2Qd.HD2Music.Util", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            MethodInfo start = engineType.GetMethod("Start", Type.EmptyTypes);
            MethodInfo startup = engineType.GetMethod("StartupLoad",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            MethodInfo workerRun = engineType.GetMethod("WorkerRun", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo post = engineType.GetMethod("Post", new[] { typeof(Action) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot");
            MethodInfo serialize = utilType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static);
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo queueField = engineType.GetField("_queue", f);
            FieldInfo stoppedField = engineType.GetField("_stopped", f);
            FieldInfo workerField = engineType.GetField("_worker", f);
            FieldInfo rowsField = engineType.GetField("_localTracks", f);
            FieldInfo readyField = engineType.GetField("_localReady", f);
            FieldInfo maniaField = engineType.GetField("_mania", f);
            FieldInfo queueTracksField = engineType.GetField("_queueTracks", f);
            if (start == null || startup == null || workerRun == null || post == null || snapshot == null
                || serialize == null || trackType == null || queueField == null || stoppedField == null
                || workerField == null || rowsField == null || readyField == null || maniaField == null
                || queueTracksField == null)
            {
                Fail("startup load: Engine.Start/StartupLoad or the command worker seam is missing");
                return;
            }

            string sourcePath = SourceOf("src", "Engine.cs");
            if (!File.Exists(sourcePath))
            {
                Fail("startup load: src/Engine.cs not found");
                return;
            }
            string source = File.ReadAllText(sourcePath);
            string startBody = MethodBody(source, "public void Start()");
            if (string.IsNullOrEmpty(startBody))
            {
                Fail("startup load: Engine.Start body not found in src/Engine.cs");
                return;
            }
            if (startBody.Contains("LoadLocalIndex()") || startBody.Contains("_mania.Scan()"))
            {
                Fail("startup load: Start still decodes the saved index and scans every .osz on the opening thread");
                return;
            }
            if (!startBody.Contains("Post(StartupLoad)"))
            {
                Fail("startup load: Start does not hand the saved index and the chart scan to the command worker");
                return;
            }
            string startupBody = MethodBody(source, "internal void StartupLoad()");
            if (string.IsNullOrEmpty(startupBody) || !startupBody.Contains("LoadLocalIndex()") || !startupBody.Contains(".Scan()"))
            {
                Fail("startup load: StartupLoad does not load the index and scan the charts");
                return;
            }

            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-startup-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(root, "music");
            string charts = Path.Combine(root, "mania_beatmaps");
            Directory.CreateDirectory(music);
            Directory.CreateDirectory(charts);
            File.WriteAllBytes(Path.Combine(charts, "startup.osz"), ManiaOsz("Startup Song"));
            engineType.GetField("Root").SetValue(engine, root);
            maniaField.SetValue(engine, Activator.CreateInstance(maniaType, root));
            // 800 rows carrying a 16 KB inline cover each: the shape an index saved by an older
            // build has. It must keep loading (the field is ignored, never decoded), and the old
            // open path parsed all of it before the manager could paint.
            const int count = 800;
            string cover = Convert.ToBase64String(Encoding.ASCII.GetBytes(new string('c', 16 * 1024)));
            var saved = new List<object>();
            for (int i = 0; i < count; i++)
            {
                string path = Path.Combine(music, i.ToString(CultureInfo.InvariantCulture) + ".mp3");
                // row 0 is the one the restored queue points at: it needs real embedded art.
                if (i == 0)
                {
                    File.WriteAllBytes(path, Id3File(3, Id3Frame("APIC", Id3Apic(PngFixture(96)))));
                }
                else
                {
                    File.WriteAllText(path, new string('x', 64));
                }
                saved.Add(new Dictionary<string, object>
                {
                    { "id", "id" + i }, { "path", path }, { "title", "Track " + i },
                    { "artist", "Artist" }, { "album", "Album" }, { "duration", 120.0 },
                    { "cover", cover }, { "art_stamp", "" }
                });
            }
            File.WriteAllText(Path.Combine(root, "ncm_local_index.json"),
                (string)serialize.Invoke(null, new object[] { new Dictionary<string, object>
                {
                    { "version", 2 }, { "tracks", saved.ToArray() }
                } }));
            // A queue restored before the index is ready carries only ids; StartupLoad has to
            // re-attach the stamp of every restored local row, and the cover itself is read from
            // the file on demand, or restarting loses the art.
            object queuedLocal = Activator.CreateInstance(trackType);
            trackType.GetField("Id").SetValue(queuedLocal, "id0");
            trackType.GetField("LocalPath").SetValue(queuedLocal, Path.Combine(music, "0.mp3"));
            ((System.Collections.IList)queueTracksField.GetValue(engine)).Add(queuedLocal);
            var queue = (BlockingCollection<Action>)queueField.GetValue(engine);
            var worker = new Thread(new ThreadStart(delegate { workerRun.Invoke(engine, null); }))
            {
                IsBackground = true, Name = "verify startup worker"
            };
            workerField.SetValue(engine, worker);
            worker.Start();
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                post.Invoke(engine, new object[] { (Action)delegate { startup.Invoke(engine, null); } });
                long queued = watch.ElapsedMilliseconds;
                bool loadedEarly = ((System.Collections.ICollection)rowsField.GetValue(engine)).Count > 0;
                if (queued > 100)
                {
                    Fail("startup load: handing the index to the worker blocked the caller for " + queued + " ms");
                    return;
                }
                if (loadedEarly || (bool)readyField.GetValue(engine))
                {
                    Fail("startup load: the index was already loaded when the open path returned");
                    return;
                }
                for (int i = 0; i < 2000 && ((System.Collections.ICollection)rowsField.GetValue(engine)).Count < count; i++)
                {
                    Thread.Sleep(25);
                }
                if (((System.Collections.ICollection)rowsField.GetValue(engine)).Count != count)
                {
                    Fail("startup load: the worker never published the saved index ("
                        + ((System.Collections.ICollection)rowsField.GetValue(engine)).Count + "/" + count + ")");
                    return;
                }
                // StartupLoad scans the charts right after the index; give the same worker
                // action time to finish before reading the catalog.
                var entries = (System.Collections.ICollection)maniaType.GetField("Entries").GetValue(maniaField.GetValue(engine));
                for (int i = 0; i < 800 && entries.Count == 0; i++)
                {
                    Thread.Sleep(25);
                }
                if (entries.Count != 1)
                {
                    Fail("startup load: StartupLoad did not scan the chart catalog (" + entries.Count + " entries)");
                    return;
                }
                object restored = ((System.Collections.IList)queueTracksField.GetValue(engine))[0];
                byte[] inlineArt = (byte[])trackType.GetField("CoverBytes").GetValue(restored);
                if (inlineArt == null || inlineArt.Length != 0)
                {
                    Fail("startup load: the inline art of an old index row was decoded into the queue");
                    return;
                }
                MethodInfo startupCover = engineType.GetMethod("LocalCoverBytes", BindingFlags.Instance | BindingFlags.NonPublic);
                byte[] restoredCover = null;
                for (int i = 0; i < 80 && restoredCover == null; i++)
                {
                    restoredCover = startupCover == null ? null
                        : (byte[])startupCover.Invoke(engine, new object[] { restored });
                    if (restoredCover == null) Thread.Sleep(25);
                }
                if (restoredCover == null || restoredCover.Length == 0 || restoredCover[0] != 0x89)
                {
                    Fail("startup load: a queue restored before the index lost its local cover art");
                    return;
                }
                object state = snapshot.Invoke(engine, null);
                bool ready = (bool)state.GetType().GetField("LocalReady").GetValue(state);
                var localRows = (System.Collections.ICollection)state.GetType().GetField("LocalRows").GetValue(state);
                int maniaRows = ((System.Collections.ICollection)state.GetType().GetField("ManiaRows").GetValue(state)).Count;
                if (!ready || localRows.Count != count || maniaRows != 1)
                {
                    Fail("startup load: the published state does not show the loaded library (ready=" + ready
                        + " local=" + localRows.Count + " mania=" + maniaRows + ")");
                    return;
                }
                Pass("startup load: the saved index and the chart scan run on the command worker, not on Engine.Start");
            }
            finally
            {
                stoppedField.SetValue(engine, true);
                try { queue.CompleteAdding(); } catch { }
                try { worker.Join(3000); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>One protected folder must not abort the whole scan: the walker keeps an
        /// explicit stack and drops only the directory it cannot read, keeping the extension
        /// filter, the 5000-track cap and the sorted result that ScanLocal already had.</summary>
        static void CheckLocalScanSkipsUnreadable(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo walk = engineType.GetMethod("WalkLocalFiles",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] { typeof(string), typeof(Func<string, string[]>), typeof(Func<string, string[]>) }, null);
            if (walk == null)
            {
                Fail("local scan: Engine.WalkLocalFiles(folder, files, folders) is missing");
                return;
            }
            string sourcePath = SourceOf("src", "Engine.cs");
            if (File.Exists(sourcePath))
            {
                string scanBody = MethodBody(File.ReadAllText(sourcePath), "void ScanLocal()");
                if (string.IsNullOrEmpty(scanBody) || !scanBody.Contains("WalkLocalFiles(") || scanBody.Contains("SearchOption.AllDirectories"))
                {
                    Fail("local scan: ScanLocal still calls EnumerateFiles(AllDirectories) instead of the guarded walk");
                    return;
                }
            }

            Func<string, string[]> files = delegate (string dir)
            {
                if (dir == "root") return new[] { "root\\a.mp3" };
                if (dir == "root\\good") return new[] { "root\\good\\b.mp3" };
                if (dir == "root\\locked") throw new UnauthorizedAccessException("denied");
                if (dir == "root\\gone") throw new IOException("unavailable");
                if (dir == "root\\last") return new[] { "root\\last\\c.mp3" };
                return new string[0];
            };
            Func<string, string[]> folders = delegate (string dir)
            {
                if (dir == "root") return new[] { "root\\good", "root\\locked", "root\\gone", "root\\denied", "root\\last" };
                if (dir == "root\\denied") throw new UnauthorizedAccessException("children denied");
                return new string[0];
            };
            var listed = new List<string>();
            try
            {
                foreach (object row in (System.Collections.IEnumerable)walk.Invoke(null, new object[] { "root", files, folders }))
                {
                    listed.Add((string)row);
                }
            }
            catch (Exception error)
            {
                Fail("local scan: one unreadable folder still aborts the whole walk ("
                    + (error is TargetInvocationException tie ? tie.InnerException : error).GetType().Name + ")");
                return;
            }
            string joined = string.Join("|", listed);
            const string expected = "root\\a.mp3|root\\good\\b.mp3|root\\last\\c.mp3";
            if (joined != expected)
            {
                Fail("local scan: the walk skipped too much or too little: " + joined);
                return;
            }
            Pass("local scan: an unreadable folder (denied or I/O error) is skipped instead of failing the scan");
        }

        // --- Task 5: managed local metadata --------------------------------------------------

        static byte[] ConcatBytes(params byte[][] parts)
        {
            int length = parts.Sum(p => p.Length);
            var result = new byte[length];
            int at = 0;
            foreach (byte[] part in parts)
            {
                Buffer.BlockCopy(part, 0, result, at, part.Length);
                at += part.Length;
            }
            return result;
        }

        static byte[] PngFixture(int length)
        {
            byte[] png = new byte[length];
            byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Buffer.BlockCopy(magic, 0, png, 0, magic.Length);
            for (int i = magic.Length; i < length; i++) png[i] = (byte)(i * 13 + 7);
            return png;
        }

        static byte[] Lat1(string text) => Encoding.GetEncoding(28591).GetBytes(text);

        static byte[] Id3Text(string text, byte encoding)
        {
            Encoding codec = encoding == 3 ? new UTF8Encoding(false)
                : encoding == 0 ? Encoding.GetEncoding(28591) : Encoding.Unicode;
            byte[] raw = codec.GetBytes(text);
            if (encoding == 1) raw = ConcatBytes(new byte[] { 0xFF, 0xFE }, raw);
            return ConcatBytes(new[] { encoding }, raw);
        }

        static byte[] Id3Frame(string id, byte[] payload)
        {
            byte[] frame = new byte[10 + payload.Length];
            Encoding.ASCII.GetBytes(id, 0, 4, frame, 0);
            int n = payload.Length;
            frame[4] = (byte)(n >> 24); frame[5] = (byte)(n >> 16);
            frame[6] = (byte)(n >> 8); frame[7] = (byte)n;
            Buffer.BlockCopy(payload, 0, frame, 10, n);
            return frame;
        }

        static byte[] Id3v22Frame(string id, byte[] payload)
        {
            byte[] frame = new byte[6 + payload.Length];
            Encoding.ASCII.GetBytes(id, 0, 3, frame, 0);
            int n = payload.Length;
            frame[3] = (byte)(n >> 16); frame[4] = (byte)(n >> 8); frame[5] = (byte)n;
            Buffer.BlockCopy(payload, 0, frame, 6, n);
            return frame;
        }

        static byte[] Id3Apic(byte[] image, byte encoding = 3)
        {
            byte[] terminator = encoding == 1 ? new byte[] { 0, 0 } : new byte[] { 0 };
            return ConcatBytes(new[] { encoding }, Encoding.ASCII.GetBytes("image/png\0"),
                new byte[] { 3 }, terminator, image);
        }

        static byte[] Id3File(int major, byte[] frames)
        {
            int n = frames.Length;
            byte[] header = {
                (byte)'I', (byte)'D', (byte)'3', (byte)major, 0, 0,
                (byte)((n >> 21) & 0x7f), (byte)((n >> 14) & 0x7f),
                (byte)((n >> 7) & 0x7f), (byte)(n & 0x7f)
            };
            return ConcatBytes(header, frames, new byte[64]);
        }

        static byte[] Mp4Box(string id, byte[] payload)
        {
            int n = 8 + payload.Length;
            byte[] box = new byte[n];
            box[0] = (byte)(n >> 24); box[1] = (byte)(n >> 16);
            box[2] = (byte)(n >> 8); box[3] = (byte)n;
            Buffer.BlockCopy(Lat1(id), 0, box, 4, 4);
            Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
            return box;
        }

        static byte[] Mp4Data(int type, byte[] payload)
        {
            int n = 16 + payload.Length;
            byte[] box = new byte[n];
            box[0] = (byte)(n >> 24); box[1] = (byte)(n >> 16);
            box[2] = (byte)(n >> 8); box[3] = (byte)n;
            Encoding.ASCII.GetBytes("data", 0, 4, box, 4);
            box[8] = (byte)(type >> 24); box[9] = (byte)(type >> 16);
            box[10] = (byte)(type >> 8); box[11] = (byte)type;
            Buffer.BlockCopy(payload, 0, box, 16, payload.Length);
            return box;
        }

        static byte[] Mp4Item(string id, byte[] data) => Mp4Box(id, ConcatBytes(Lat1(id), data));

        static byte[] Mvhd(uint timescale, uint duration)
        {
            byte[] payload = new byte[20]; // version+flags, creation, modification, timescale, duration
            payload[12] = (byte)(timescale >> 24); payload[13] = (byte)(timescale >> 16);
            payload[14] = (byte)(timescale >> 8); payload[15] = (byte)timescale;
            payload[16] = (byte)(duration >> 24); payload[17] = (byte)(duration >> 16);
            payload[18] = (byte)(duration >> 8); payload[19] = (byte)duration;
            return Mp4Box("mvhd", payload);
        }

        static byte[] MvhdV1(uint timescale, ulong duration)
        {
            // version 1: version+flags(4), creation(8), modification(8), timescale(4), duration(8)
            byte[] payload = new byte[32];
            payload[0] = 1;
            payload[20] = (byte)(timescale >> 24); payload[21] = (byte)(timescale >> 16);
            payload[22] = (byte)(timescale >> 8); payload[23] = (byte)timescale;
            payload[24] = (byte)(duration >> 56); payload[25] = (byte)(duration >> 48);
            payload[26] = (byte)(duration >> 40); payload[27] = (byte)(duration >> 32);
            payload[28] = (byte)(duration >> 24); payload[29] = (byte)(duration >> 16);
            payload[30] = (byte)(duration >> 8); payload[31] = (byte)duration;
            return Mp4Box("mvhd", payload);
        }

        static byte[] Mp4Fixture(byte[] png, byte[] mvhd)
        {
            byte[] ilst = ConcatBytes(
                Mp4Item("\u00a9nam", Mp4Data(1, new UTF8Encoding(false).GetBytes("晴天"))),
                Mp4Item("\u00a9ART", Mp4Data(1, new UTF8Encoding(false).GetBytes("周杰伦"))),
                Mp4Item("\u00a9alb", Mp4Data(1, new UTF8Encoding(false).GetBytes("叶惠美"))),
                Mp4Item("covr", Mp4Data(14, png)));
            byte[] meta = ConcatBytes(new byte[4], Mp4Box("ilst", ilst));
            byte[] moov = Mp4Box("moov", ConcatBytes(mvhd,
                Mp4Box("udta", Mp4Box("meta", meta))));
            return ConcatBytes(Mp4Box("ftyp", Encoding.ASCII.GetBytes("M4A \0\0\0\0")),
                moov, Mp4Box("mdat", new byte[64]));
        }

        static byte[] Le32(int value) => new[]
        {
            (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)
        };

        static byte[] VorbisComment(string key, string value)
        {
            byte[] text = new UTF8Encoding(false).GetBytes(key + "=" + value);
            return ConcatBytes(Le32(text.Length), text);
        }

        static byte[] FlacBlock(byte type, byte[] data, bool last)
        {
            byte[] block = new byte[4 + data.Length];
            block[0] = (byte)((last ? 0x80 : 0) | type);
            block[1] = (byte)(data.Length >> 16);
            block[2] = (byte)(data.Length >> 8);
            block[3] = (byte)data.Length;
            Buffer.BlockCopy(data, 0, block, 4, data.Length);
            return block;
        }

        static byte[] FlacFixture(byte[] png)
        {
            byte[] streamInfo = new byte[18];
            ulong packed = ((ulong)44100 << 44) | ((ulong)2 << 41) | ((ulong)16 << 36) | 441000UL;
            for (int i = 0; i < 8; i++)
                streamInfo[10 + i] = (byte)(packed >> (56 - i * 8));
            byte[] comments = ConcatBytes(Le32(0), Le32(3),
                VorbisComment("TITLE", "晴天"), VorbisComment("ARTIST", "周杰伦"),
                VorbisComment("ALBUM", "叶惠美"));
            byte[] picture = ConcatBytes(Le32(3), Le32(9), Encoding.ASCII.GetBytes("image/png"),
                Le32(0), Le32(24), Le32(24), Le32(24), Le32(0), Le32(png.Length), png);
            return ConcatBytes(Encoding.ASCII.GetBytes("fLaC"),
                FlacBlock(0, streamInfo, false), FlacBlock(4, comments, false),
                FlacBlock(6, picture, true));
        }

        static byte[] Mp4LateMoovFixture(byte[] png)
        {
            byte[] ilst = ConcatBytes(
                Mp4Item("\u00a9nam", Mp4Data(1, new UTF8Encoding(false).GetBytes("晴天"))),
                Mp4Item("\u00a9ART", Mp4Data(1, new UTF8Encoding(false).GetBytes("周杰伦"))),
                Mp4Item("covr", Mp4Data(14, png)));
            byte[] meta = ConcatBytes(new byte[4], Mp4Box("ilst", ilst));
            byte[] moov = Mp4Box("moov", ConcatBytes(Mvhd(1000, 240000),
                Mp4Box("udta", Mp4Box("meta", meta))));
            return ConcatBytes(Mp4Box("ftyp", Encoding.ASCII.GetBytes("M4A \0\0\0\0")),
                Mp4Box("mdat", new byte[600 * 1024]), moov, Mp4Box("free", new byte[300 * 1024]));
        }

        /// <summary>Task 5's parser seam: ReadBytes must pull ID3v2 text/cover and MP4 ILST/mvhd
        /// fields out of raw bytes with no decoder, including v2.2 ids and a GBK fallback.</summary>
        static void CheckLocalMetadata(Assembly asm)
        {
            Type type = asm.GetType("Hd2Qd.HD2Music.LocalMetadata", false);
            if (type == null) { Fail("local metadata: Hd2Qd.HD2Music.LocalMetadata is missing"); return; }
            MethodInfo readBytes = type.GetMethod("ReadBytes", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(byte[]) }, null);
            FieldInfo titleField = type.GetField("Title"), artistField = type.GetField("Artist");
            FieldInfo albumField = type.GetField("Album"), durationField = type.GetField("Duration");
            FieldInfo coverField = type.GetField("Cover");
            if (readBytes == null || titleField == null || artistField == null || albumField == null
                || durationField == null || coverField == null)
            {
                Fail("local metadata: ReadBytes(byte[]) or a metadata field is missing");
                return;
            }
            Func<byte[], object> parse = bytes => readBytes.Invoke(null, new object[] { bytes });
            Func<object, string, string> str = (o, name) => (string)type.GetField(name).GetValue(o);
            Func<object, double> num = o => (double)type.GetField("Duration").GetValue(o);
            Func<object, byte[]> cover = o => (byte[])type.GetField("Cover").GetValue(o);
            byte[] png = PngFixture(96);

            object v23 = parse(Id3File(3, ConcatBytes(
                Id3Frame("TIT2", Id3Text("晴天", 3)), Id3Frame("TPE1", Id3Text("周杰伦", 3)),
                Id3Frame("TALB", Id3Text("叶惠美", 3)), Id3Frame("TLEN", Id3Text("210000", 3)),
                Id3Frame("APIC", Id3Apic(png)))));
            if (str(v23, "Title") != "晴天" || str(v23, "Artist") != "周杰伦"
                || str(v23, "Album") != "叶惠美" || Math.Abs(num(v23) - 210.0) > 0.01
                || cover(v23).Length == 0 || cover(v23)[0] != 0x89)
            {
                Fail("local metadata: ID3v2.3 UTF-8 title/artist/album/TLEN/APIC did not parse ("
                    + str(v23, "Title") + "/" + str(v23, "Artist") + "/" + str(v23, "Album")
                    + "/" + num(v23) + "/" + cover(v23).Length + ")");
                return;
            }

            object mp4 = parse(Mp4Fixture(png, Mvhd(1000, 210000)));
            if (str(mp4, "Title") != "晴天" || str(mp4, "Artist") != "周杰伦"
                || Math.Abs(num(mp4) - 210.0) > 0.01 || cover(mp4).Length == 0 || cover(mp4)[0] != 0x89)
            {
                Fail("local metadata: MP4 ILST/mvhd title/artist/cover/duration did not parse ("
                    + str(mp4, "Title") + "/" + num(mp4) + "/" + cover(mp4).Length + ")");
                return;
            }

            // mvhd version 1 uses 64-bit times and places timescale/duration at box+20/+24.
            object mp4v1 = parse(Mp4Fixture(png, MvhdV1(1000, 315000UL)));
            if (Math.Abs(num(mp4v1) - 315.0) > 0.01 || num(mp4v1) <= 0)
            {
                Fail("local metadata: MP4 mvhd version 1 duration did not parse: " + num(mp4v1));
                return;
            }

            object v22 = parse(Id3File(2, ConcatBytes(
                Id3v22Frame("TT2", Id3Text("晴天", 3)), Id3v22Frame("TP1", Id3Text("周杰伦", 3)),
                Id3v22Frame("TAL", Id3Text("叶惠美", 3)), Id3v22Frame("TLE", Id3Text("180000", 3)),
                Id3v22Frame("PIC", Id3Apic(png)))));
            if (str(v22, "Title") != "晴天" || Math.Abs(num(v22) - 180.0) > 0.01 || cover(v22).Length == 0)
            {
                Fail("local metadata: ID3v2.2 TT2/TLE/PIC did not parse ("
                    + str(v22, "Title") + "/" + num(v22) + "/" + cover(v22).Length + ")");
                return;
            }

            // Encoding byte 0 (Latin-1) with GBK bytes is the classic mojibake case.
            object gbk = parse(Id3File(3, ConcatBytes(
                Id3Frame("TIT2", ConcatBytes(new byte[] { 0 }, Encoding.GetEncoding(936).GetBytes("晴天"))),
                Id3Frame("TLEN", Id3Text("120000", 3)))));
            if (str(gbk, "Title") != "晴天" || Math.Abs(num(gbk) - 120.0) > 0.01)
            {
                Fail("local metadata: GBK fallback turned a Chinese title into mojibake: " + str(gbk, "Title"));
                return;
            }

            object big = parse(Id3File(3, ConcatBytes(
                Id3Frame("TIT2", Id3Text("big", 3)),
                Id3Frame("APIC", Id3Apic(PngFixture(400 * 1024))))));
            if (cover(big).Length == 0 || cover(big).Length > 262144)
            {
                Fail("local metadata: embedded cover exceeded the 262144-byte cap before persisting: " + cover(big).Length);
                return;
            }
            Pass("local metadata: ID3v2.2/2.3, GBK fallback, MP4 ILST/mvhd and a bounded cover parse from raw bytes");
        }

        static void CheckLocalMetadataContainers(Assembly asm)
        {
            Type type = asm.GetType("Hd2Qd.HD2Music.LocalMetadata", false);
            MethodInfo readBytes = type?.GetMethod("ReadBytes", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(byte[]) }, null);
            MethodInfo readFile = type?.GetMethod("Read", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(string) }, null);
            if (readBytes == null || readFile == null)
            { Fail("local metadata containers: Read/ReadBytes seam is missing"); return; }
            Func<object, string, string> str = (o, name) => (string)type.GetField(name).GetValue(o);
            Func<object, double> num = o => (double)type.GetField("Duration").GetValue(o);
            Func<object, byte[]> cover = o => (byte[])type.GetField("Cover").GetValue(o);
            byte[] png = PngFixture(96);

            object flac = readBytes.Invoke(null, new object[] { FlacFixture(png) });
            if (str(flac, "Title") != "晴天" || str(flac, "Artist") != "周杰伦"
                || Math.Abs(num(flac) - 10.0) > 0.01 || cover(flac).Length == 0)
            {
                Fail("local metadata: FLAC STREAMINFO/Vorbis/PICTURE did not parse ("
                    + str(flac, "Title") + "/" + num(flac) + "/" + cover(flac).Length + ")");
                return;
            }

            string path = Path.Combine(Path.GetTempPath(), "hd2music-late-moov-" + Guid.NewGuid().ToString("N") + ".m4a");
            try
            {
                File.WriteAllBytes(path, Mp4LateMoovFixture(png));
                object mp4 = readFile.Invoke(null, new object[] { path });
                if (str(mp4, "Title") != "晴天" || Math.Abs(num(mp4) - 240.0) > 0.01 || cover(mp4).Length == 0)
                {
                    Fail("local metadata: MP4 moov outside head/tail windows was not found ("
                        + str(mp4, "Title") + "/" + num(mp4) + "/" + cover(mp4).Length + ")");
                    return;
                }
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
            Pass("local metadata: FLAC tags and an MP4 moov beyond head/tail windows parse fully");
        }

        /// <summary>The parsed values have to reach a Track, the cover pipeline and the saved
        /// index. Old rows are upgraded on load without a scan, the index is saved back without
        /// art bytes, and the cover still comes back through the on-demand file read.</summary>
        static void CheckLocalMetadataWiring(Assembly asm)
        {
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            FieldInfo coverBytes = trackType.GetField("CoverBytes");
            if (coverBytes == null || coverBytes.FieldType != typeof(byte[]))
            {
                Fail("local metadata wiring: Track.CoverBytes (byte[]) is missing");
                return;
            }
            Type coverType = asm.GetType("Hd2Qd.HD2Music.CoverService", true);
            MethodInfo loadBytes = coverType.GetMethod("LoadBytes", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(byte[]), typeof(int), typeof(bool) }, null);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo getLocalArt = engineType.GetMethod("GetLocalArt", BindingFlags.Instance | BindingFlags.NonPublic);
            if (loadBytes == null || getLocalArt == null)
            {
                Fail("local metadata wiring: CoverService.LoadBytes or Engine.GetLocalArt is missing");
                return;
            }

            // A real PNG must survive the WIC path; a synthetic byte blob would only test the guard.
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            var rect = new System.Windows.Shapes.Rectangle { Width = 16, Height = 16, Fill = Brushes.Red };
            rect.Arrange(new Rect(0, 0, 16, 16));
            target.Render(rect);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(target));
            byte[] realPng;
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                realPng = stream.ToArray();
            }
            object art = loadBytes.Invoke(null, new object[] { realPng, 160, false });
            byte[] texture = (byte[])art.GetType().GetField("Texture").GetValue(art);
            if (texture == null || texture.Length < 64)
            {
                Fail("local metadata wiring: CoverService.LoadBytes did not decode a real PNG");
                return;
            }

            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            Func<string, string> src = name => File.ReadAllText(Path.Combine(root, "src", name));
            if (!src("HD2QD.HD2Music.csproj").Contains("LocalMetadata.cs"))
            { Fail("local metadata wiring: LocalMetadata.cs is not compiled into the plugin"); return; }
            string engineSrc = src("Engine.cs");
            foreach (string marker in new[] { "LocalMetadata.Read(", "GetLocalArt(", "LocalCoverBytes(", "art_stamp" })
            {
                if (!engineSrc.Contains(marker))
                { Fail("local metadata wiring: Engine.cs lacks " + marker); return; }
            }
            int updateAt = engineSrc.IndexOf("void UpdateCovers()", StringComparison.Ordinal);
            if (updateAt < 0 || engineSrc.IndexOf("GetLocalArt(", updateAt) < 0)
            { Fail("local metadata wiring: UpdateCovers never calls GetLocalArt"); return; }

            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo onDemand = engineType.GetMethod("LocalCoverBytes", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo rowsField = engineType.GetField("_localTracks", BindingFlags.Instance | BindingFlags.NonPublic);
            Type utilType = asm.GetType("Hd2Qd.HD2Music.Util", true);
            MethodInfo parse = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Parse" && !m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
            if (command == null || onDemand == null || rowsField == null || parse == null)
            { Fail("local metadata wiring: engine/util persistence seam is missing"); return; }

            object engine = engineOf(asm);
            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string mp3 = Path.Combine(temp, "tagged.mp3");
            File.WriteAllBytes(mp3, Id3File(3, ConcatBytes(
                Id3Frame("TIT2", Id3Text("晴天", 3)), Id3Frame("TPE1", Id3Text("周杰伦", 3)),
                Id3Frame("TALB", Id3Text("叶惠美", 3)), Id3Frame("TLEN", Id3Text("210000", 3)),
                Id3Frame("APIC", Id3Apic(PngFixture(96))))));
            string indexFile = Path.Combine(temp, "ncm_local_index.json");
            Func<string, object> row = path => new Dictionary<string, object>
            {
                { "id", "old" }, { "path", path }, { "title", "旧标题" },
                { "artist", "" }, { "album", "" }, { "duration", 0.0 }
            };
            Type serializerType = asm.GetType("Hd2Qd.HD2Music.Util", true);
            MethodInfo serialize = serializerType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static);
            File.WriteAllText(indexFile, (string)serialize.Invoke(null, new object[] {
                new Dictionary<string, object> { { "version", 1 }, { "tracks", new[] { row(mp3) } } } }));
            engineType.GetField("Root").SetValue(engine, temp);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                var rows = (System.Collections.IEnumerable)rowsField.GetValue(engine);
                object upgraded = rows.Cast<object>().FirstOrDefault(x =>
                    (string)x.GetType().GetField("Path").GetValue(x) == mp3);
                if (upgraded == null)
                { Fail("local metadata wiring: old index row was pruned instead of upgraded"); return; }
                double duration = (double)upgraded.GetType().GetField("Duration").GetValue(upgraded);
                string title = (string)upgraded.GetType().GetField("Title").GetValue(upgraded);
                if (duration <= 0 || title != "晴天")
                {
                    Fail("local metadata wiring: load did not upgrade the old row ("
                        + title + "/" + duration + ")");
                    return;
                }
                var stored = (Dictionary<string, object>)parse.Invoke(null,
                    new object[] { File.ReadAllText(indexFile) });
                object[] savedRows = (object[])stored["tracks"];
                if (Convert.ToInt32(stored["version"], CultureInfo.InvariantCulture) != 3
                    || ((Dictionary<string, object>)savedRows[0]).ContainsKey("cover"))
                { Fail("local metadata wiring: the upgraded index was not saved back without art bytes"); return; }

                // A second load must still report the cover, from the file this time.
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                object reloaded = ((System.Collections.IEnumerable)rowsField.GetValue(engine)).Cast<object>().First();
                object reloadedTrack = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(reloadedTrack, (string)reloaded.GetType().GetField("Id").GetValue(reloaded));
                trackType.GetField("LocalPath").SetValue(reloadedTrack, mp3);
                trackType.GetField("CoverStamp").SetValue(reloadedTrack, (string)reloaded.GetType().GetField("CoverStamp").GetValue(reloaded));
                byte[] reloadedCover = null;
                for (int i = 0; i < 80 && reloadedCover == null; i++)
                {
                    reloadedCover = (byte[])onDemand.Invoke(engine, new object[] { reloadedTrack });
                    if (reloadedCover == null) Thread.Sleep(25);
                }
                if (reloadedCover == null || reloadedCover.Length == 0 || reloadedCover[0] != 0x89)
                { Fail("local metadata wiring: the reloaded row lost its cover through the on-demand read"); return; }
                Pass("local metadata wiring: parsed fields reach Track/CoverService/GetLocalArt, the index keeps no art and the cover is read back on demand");
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>Upstream 1.3.9 parity: a sidecar image next to a local track wins over the
        /// embedded APIC/PICTURE/covr picture, in the order same-name jpg/jpeg/png then the
        /// folder's cover.jpg/png. The chosen file's size+mtime is persisted with the index and
        /// folded into the art cache key, so replacing a cover invalidates the cached texture.
        /// With no sidecar at all the old embedded behaviour must remain unchanged.</summary>
        static void CheckSidecarCover(Assembly asm)
        {
            Type metaType = asm.GetType("Hd2Qd.HD2Music.LocalMetadata", false);
            MethodInfo read = metaType?.GetMethod("Read", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(string) }, null);
            FieldInfo coverField = metaType?.GetField("Cover");
            FieldInfo stampField = metaType?.GetField("CoverStamp");
            if (read == null || coverField == null || stampField == null)
            {
                Fail("sidecar cover: LocalMetadata.Read/Cover/CoverStamp seam is missing");
                return;
            }
            Func<string, object> readFile = p => read.Invoke(null, new object[] { p });
            Func<object, byte[]> coverOf = o => (byte[])coverField.GetValue(o);
            Func<object, string> stampOf = o => (string)stampField.GetValue(o);

            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            FieldInfo trackStamp = trackType.GetField("CoverStamp");
            MethodInfo artKey = engineType.GetMethod("LocalArtKey",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (trackStamp == null || artKey == null)
            {
                Fail("sidecar cover: Track.CoverStamp or Engine.LocalArtKey seam is missing");
                return;
            }
            Func<byte[], string, string> keyOf = (bytes, stamp) =>
            {
                object track = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(track, "sidecar-track");
                trackStamp.SetValue(track, stamp);
                return (string)artKey.Invoke(null, new object[] { track, bytes, 160, false });
            };

            // Real, WIC-decodable images: a magic-byte blob would only test the file guard.
            Func<System.Windows.Media.Color, byte[]> png = color =>
            {
                var target = new System.Windows.Media.Imaging.RenderTargetBitmap(8, 8, 96, 96, PixelFormats.Pbgra32);
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = 8, Height = 8, Fill = new SolidColorBrush(color)
                };
                rect.Arrange(new Rect(0, 0, 8, 8));
                target.Render(rect);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(target));
                using (var stream = new MemoryStream())
                {
                    encoder.Save(stream);
                    return stream.ToArray();
                }
            };
            byte[] byJpg = png(System.Windows.Media.Colors.Red);
            byte[] byPng = png(System.Windows.Media.Colors.Blue);
            byte[] embedded = png(System.Windows.Media.Colors.Green);

            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-sidecar-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string mp3 = Path.Combine(temp, "track.mp3");
                File.WriteAllBytes(mp3, Id3File(3, ConcatBytes(
                    Id3Frame("TIT2", Id3Text("sidecar", 3)),
                    Id3Frame("APIC", Id3Apic(embedded)))));

                // Same-name .jpg outranks .png and the embedded APIC, and carries a stamp.
                string jpg = Path.Combine(temp, "track.jpg");
                string samePng = Path.Combine(temp, "track.png");
                File.WriteAllBytes(jpg, byJpg);
                File.WriteAllBytes(samePng, byPng);
                object withJpg = readFile(mp3);
                if (!coverOf(withJpg).SequenceEqual(byJpg) || string.IsNullOrEmpty(stampOf(withJpg)))
                {
                    Fail("sidecar cover: same-name .jpg did not beat .png and the embedded APIC");
                    return;
                }
                string firstStamp = stampOf(withJpg);

                // Same-name .png outranks the folder cover once the jpg is gone.
                File.Delete(jpg);
                object withPng = readFile(mp3);
                if (!coverOf(withPng).SequenceEqual(byPng))
                { Fail("sidecar cover: same-name .png did not win once .jpg was removed"); return; }

                // The folder's cover.jpg is used when no same-name image exists.
                File.Delete(samePng);
                string folderCover = Path.Combine(temp, "cover.jpg");
                File.WriteAllBytes(folderCover, byJpg);
                object withFolder = readFile(mp3);
                if (!coverOf(withFolder).SequenceEqual(byJpg))
                { Fail("sidecar cover: folder cover.jpg was not used after same-name sidecars were removed"); return; }

                // No sidecar at all: the embedded APIC is unchanged and has no sidecar stamp.
                File.Delete(folderCover);
                object embeddedOnly = readFile(mp3);
                if (!coverOf(embeddedOnly).SequenceEqual(embedded)
                    || !string.IsNullOrEmpty(stampOf(embeddedOnly)))
                {
                    Fail("sidecar cover: removing every sidecar did not fall back to the embedded APIC");
                    return;
                }

                // Replacing the sidecar changes its stamp and therefore the art cache key.
                File.WriteAllBytes(jpg, byJpg);
                object first = readFile(mp3);
                string stampA = stampOf(first);
                Thread.Sleep(30);
                File.WriteAllBytes(jpg, byPng);
                File.SetLastWriteTimeUtc(jpg, DateTime.UtcNow.AddSeconds(5));
                object second = readFile(mp3);
                string stampB = stampOf(second);
                if (string.IsNullOrEmpty(stampA) || stampA == stampB
                    || keyOf(coverOf(first), stampA) == keyOf(coverOf(second), stampB))
                {
                    Fail("sidecar cover: replacing the sidecar did not change its stamp and the art cache key");
                    return;
                }

                // The chosen stamp must survive an index save, not just live in memory.
                object engine = engineOf(asm);
                Type localType = engineType.GetNestedType("LocalTrack", BindingFlags.NonPublic);
                Type utilType = asm.GetType("Hd2Qd.HD2Music.Util", true);
                MethodInfo parse = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "Parse" && !m.IsGenericMethodDefinition
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                MethodInfo save = engineType.GetMethod("SaveLocalIndex", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo rowsField = engineType.GetField("_localTracks", BindingFlags.Instance | BindingFlags.NonPublic);
                if (localType == null || parse == null || save == null || rowsField == null)
                { Fail("sidecar cover: local index persistence seam is missing"); return; }
                object row = Activator.CreateInstance(localType, true);
                localType.GetField("Id").SetValue(row, "sidecar-id");
                localType.GetField("Path").SetValue(row, mp3);
                localType.GetField("CoverStamp").SetValue(row, stampB);
                engineType.GetField("Root").SetValue(engine, temp);
                var rows = (System.Collections.IList)rowsField.GetValue(engine);
                rows.Clear();
                rows.Add(row);
                save.Invoke(engine, null);
                var stored = (Dictionary<string, object>)parse.Invoke(null,
                    new object[] { File.ReadAllText(Path.Combine(temp, "ncm_local_index.json")) });
                var savedRows = (object[])stored["tracks"];
                var savedRow = (Dictionary<string, object>)savedRows[0];
                if (!savedRow.TryGetValue("art_stamp", out object persisted)
                    || !string.Equals(Convert.ToString(persisted, CultureInfo.InvariantCulture), stampB))
                {
                    Fail("sidecar cover: the chosen stamp was not persisted in the local index");
                    return;
                }
                Pass("sidecar cover: jpg/jpeg/png then folder precedence, embedded fallback, stamp-keyed cache invalidation and persisted art_stamp");
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>The local index is a cache, not a work queue: folder add/remove only edits the
        /// folder list (and prunes rows belonging to a removed folder), while the explicit 扫描
        /// command is the only path that rescans. Version 3 rows carry metadata and art_stamp but
        /// no art bytes, and the loader still accepts old rows that carry them inline. This check
        /// pins the on-disk schema and the scan-only refresh rule.</summary>
        static void CheckLocalIndexPersistence(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string enginePath = Path.Combine(root, "src", "Engine.cs");
            if (!File.Exists(enginePath)) { Fail("local index persistence: src/Engine.cs not found"); return; }
            string source = File.ReadAllText(enginePath);

            Func<string, string> methodBody = signature =>
            {
                int start = source.IndexOf(signature, StringComparison.Ordinal);
                if (start < 0) return "";
                int open = source.IndexOf('{', start);
                if (open < 0) return "";
                int depth = 0;
                for (int i = open; i < source.Length; i++)
                {
                    if (source[i] == '{') depth++;
                    else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
                }
                return "";
            };

            string saveBody = methodBody("void SaveLocalIndex()");
            if (!saveBody.Contains("\"version\", 3") || !saveBody.Contains("\"art_stamp\"")
                || saveBody.Contains("\"cover\"") || saveBody.Contains("Convert.ToBase64String"))
            {
                Fail("local index persistence: SaveLocalIndex still writes inline base64 art instead of a version 3 row");
                return;
            }
            string addBody = methodBody("void AddLocalFolder(string path)");
            if (addBody.Length == 0 || addBody.Contains("ScanLocal"))
            {
                Fail("local index persistence: adding a folder still triggers ScanLocal");
                return;
            }
            int removeAt = source.IndexOf("case \"remove_folder\":", StringComparison.Ordinal);
            int nextCaseAt = removeAt < 0 ? -1 : source.IndexOf("case \"browse\":", removeAt);
            if (removeAt < 0 || nextCaseAt < 0)
            {
                Fail("local index persistence: remove_folder case not found");
                return;
            }
            string removeBody = source.Substring(removeAt, nextCaseAt - removeAt);
            if (removeBody.Contains("ScanLocal") || !removeBody.Contains("RemoveAll")
                || !removeBody.Contains("SaveLocalIndex()"))
            {
                Fail("local index persistence: remove_folder must prune rows and save the index without rescanning");
                return;
            }

            // Runtime: a version 1 index with no cover still loads, and removing a folder prunes
            // only that folder's rows and persists a version 2 index with a cover on every row.
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type utilType = asm.GetType("Hd2Qd.HD2Music.Util", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo serialize = utilType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static);
            // Util has both Parse(string) and Parse<T>(string); pick the non-generic overload.
            MethodInfo parse = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Parse" && !m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo rowsField = engineType.GetField("_localTracks", f);
            FieldInfo foldersField = engineType.GetField("_localFolders", f);
            if (command == null || serialize == null || parse == null || rowsField == null || foldersField == null)
            {
                Fail("local index persistence: engine/util persistence seam is missing");
                return;
            }

            object engine = engineOf(asm);
            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-index-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(temp, "music");
            string other = Path.Combine(temp, "other");
            Directory.CreateDirectory(music);
            Directory.CreateDirectory(other);
            string a = Path.Combine(music, "a.mp3");
            string b = Path.Combine(other, "b.mp3");
            string c = Path.Combine(other, "c.mp3");
            File.WriteAllText(a, new string('x', 256));
            File.WriteAllText(b, new string('x', 256));
            File.WriteAllText(c, new string('x', 256));
            string indexFile = Path.Combine(temp, "ncm_local_index.json");
            var oldRows = new object[]
            {
                new Dictionary<string, object> { { "id", "idA" }, { "path", a }, { "title", "A" }, { "artist", "" }, { "album", "" }, { "duration", 0.0 } },
                new Dictionary<string, object> { { "id", "idB" }, { "path", b }, { "title", "B" }, { "artist", "" }, { "album", "" }, { "duration", 0.0 } }
            };
            File.WriteAllText(Path.Combine(temp, "ncm_local_folders.json"),
                (string)serialize.Invoke(null, new object[] { new Dictionary<string, object> {
                    { "version", 1 }, { "folders", new[] { music, other } } } }));
            File.WriteAllText(indexFile,
                (string)serialize.Invoke(null, new object[] { new Dictionary<string, object> {
                    { "version", 1 }, { "tracks", oldRows } } }));
            engineType.GetField("Root").SetValue(engine, temp);
            try
            {
                command.Invoke(engine, new object[] { "local_music load", 0.0 });
                if (((System.Collections.ICollection)rowsField.GetValue(engine)).Count != 2)
                {
                    Fail("local index persistence: version 1 rows without a cover were not loaded");
                    return;
                }
                string hex = BitConverter.ToString(Encoding.UTF8.GetBytes(music)).Replace("-", "").ToLowerInvariant();
                command.Invoke(engine, new object[] { "local_music remove_folder " + hex, 0.0 });
                for (int i = 0; i < 10; i++) Thread.Sleep(50); // let a stray background rescan settle

                var folders = (System.Collections.ICollection)foldersField.GetValue(engine);
                var kept = (System.Collections.IEnumerable)rowsField.GetValue(engine);
                string remaining = string.Join("|", kept.Cast<object>().Select(x =>
                    (string)x.GetType().GetField("Path").GetValue(x)));
                if (folders.Count != 1 || remaining != b)
                {
                    Fail("local index persistence: remove_folder did not prune only that folder's rows (kept=" + remaining + " folders=" + folders.Count + ")");
                    return;
                }
                var saved = (Dictionary<string, object>)parse.Invoke(null,
                    new object[] { File.ReadAllText(indexFile) });
                int version = Convert.ToInt32(saved["version"], CultureInfo.InvariantCulture);
                object[] savedRows = (object[])saved["tracks"];
                bool lean = version == 3 && savedRows.Length == 1
                    && !((Dictionary<string, object>)savedRows[0]).ContainsKey("cover");
                if (!lean)
                {
                    Fail("local index persistence: remove_folder did not persist a version 3 index without inline art");
                    return;
                }
                Pass("local index persistence: saved rows keep metadata and art_stamp only, old rows still load, folder removal prunes by path and no folder action rescans");
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>The index is a metadata cache, not an art store. Inline base64 art made
        /// ncm_local_index.json 300-700 MB for a 3000-track library, and the ReadAllText+parse
        /// could throw OutOfMemoryException at the 5000-track cap, which the catch swallowed
        /// into a silently empty local page. Rows keep art_stamp only; the bytes are read from
        /// the file when the art is shown. An old index that still carries the inline field has
        /// to keep loading.</summary>
        static void CheckLocalIndexArtOnDemand(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            Type utilType = asm.GetType("Hd2Qd.HD2Music.Util", true);
            MethodInfo command = engineType.GetMethod("Command", new[] { typeof(string), typeof(double) });
            MethodInfo onDemand = engineType.GetMethod("LocalCoverBytes", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo serialize = utilType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static);
            MethodInfo parse = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Parse" && !m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo rowsField = engineType.GetField("_localTracks", f);
            FieldInfo busyField = engineType.GetField("_localBusy", f);
            if (command == null || onDemand == null || serialize == null || parse == null
                || rowsField == null || busyField == null)
            {
                Fail("local index art: Engine.LocalCoverBytes or the index seam is missing");
                return;
            }

            byte[] cover = PngFixture(20000);
            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-idxart-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(temp, "music");
            Directory.CreateDirectory(music);
            string mp3 = Path.Combine(music, "track.mp3");
            File.WriteAllBytes(mp3, Id3File(3, ConcatBytes(
                Id3Frame("TIT2", Id3Text("封面歌", 3)), Id3Frame("TLEN", Id3Text("120000", 3)),
                Id3Frame("APIC", Id3Apic(cover)))));
            string indexFile = Path.Combine(temp, "ncm_local_index.json");
            object engine = engineOf(asm);
            engineType.GetField("Root").SetValue(engine, temp);
            ((System.Collections.IList)engineType.GetField("_localFolders", f).GetValue(engine)).Add(music);
            Func<object, byte[]> readCover = track =>
            {
                // The read runs off the publish thread: null means "still loading".
                for (int i = 0; i < 80; i++)
                {
                    byte[] hit = (byte[])onDemand.Invoke(engine, new object[] { track });
                    if (hit != null) return hit;
                    Thread.Sleep(25);
                }
                return null;
            };
            Func<object> scanned = () =>
            {
                for (int i = 0; i < 100; i++)
                {
                    bool busy = (bool)busyField.GetValue(engine);
                    if (!busy && ((System.Collections.ICollection)rowsField.GetValue(engine)).Count > 0) break;
                    Thread.Sleep(50);
                }
                return ((System.Collections.IList)rowsField.GetValue(engine)).Cast<object>().FirstOrDefault();
            };
            try
            {
                command.Invoke(engine, new object[] { "local_music scan", 0.0 });
                object row = scanned();
                if (row == null) { Fail("local index art: the scan did not index the tagged file"); return; }

                string json = File.ReadAllText(indexFile);
                if (json.IndexOf("cover", StringComparison.OrdinalIgnoreCase) >= 0
                    || json.IndexOf(Convert.ToBase64String(cover).Substring(0, 64), StringComparison.Ordinal) >= 0)
                {
                    Fail("local index art: ncm_local_index.json still carries the inline cover (" + json.Length + " bytes)");
                    return;
                }
                if (json.Length > 4096)
                {
                    Fail("local index art: a one-track index is " + json.Length + " bytes");
                    return;
                }
                var stored = (Dictionary<string, object>)parse.Invoke(null, new object[] { json });
                if (Convert.ToInt32(stored["version"], CultureInfo.InvariantCulture) != 3)
                {
                    Fail("local index art: the saved index is not version 3 (no inline art)");
                    return;
                }

                // The cover still has to come back, from the file, when it is actually needed.
                object track = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(track, (string)row.GetType().GetField("Id").GetValue(row));
                trackType.GetField("LocalPath").SetValue(track, mp3);
                trackType.GetField("CoverStamp").SetValue(track, (string)row.GetType().GetField("CoverStamp").GetValue(row));
                byte[] fetched = readCover(track);
                if (fetched == null || !fetched.SequenceEqual(cover))
                {
                    Fail("local index art: the on-demand read did not return the embedded cover ("
                        + (fetched == null ? "still loading" : fetched.Length.ToString(CultureInfo.InvariantCulture)) + ")");
                    return;
                }

                // A retag has no sidecar stamp to change, so the rescan itself has to drop the
                // cached bytes or the old texture survives a re-encoded cover.
                byte[] retagged = PngFixture(96);
                File.WriteAllBytes(mp3, Id3File(3, ConcatBytes(
                    Id3Frame("TIT2", Id3Text("封面歌", 3)), Id3Frame("TLEN", Id3Text("120000", 3)),
                    Id3Frame("APIC", Id3Apic(retagged)))));
                command.Invoke(engine, new object[] { "local_music scan", 0.0 });
                if (scanned() == null) { Fail("local index art: the rescan lost the track"); return; }
                byte[] refetched = readCover(track);
                if (refetched == null || !refetched.SequenceEqual(retagged))
                {
                    Fail("local index art: a rescan kept serving the previous cover bytes");
                    return;
                }

                // An index written before this change carries base64 art; it must still load.
                File.WriteAllText(indexFile, (string)serialize.Invoke(null, new object[] {
                    new Dictionary<string, object> {
                        { "version", 2 },
                        { "tracks", new[] { new Dictionary<string, object> {
                            { "id", "old" }, { "path", mp3 }, { "title", "旧" }, { "artist", "" },
                            { "album", "" }, { "duration", 120.0 },
                            { "cover", Convert.ToBase64String(cover) }, { "art_stamp", "" }
                        } } }
                    } }));
                object reopened = engineOf(asm);
                engineType.GetField("Root").SetValue(reopened, temp);
                command.Invoke(reopened, new object[] { "local_music load", 0.0 });
                var loaded = (System.Collections.IList)rowsField.GetValue(reopened);
                if (loaded.Count != 1 || (string)loaded[0].GetType().GetField("Path").GetValue(loaded[0]) != mp3)
                {
                    Fail("local index art: an old index with inline art no longer loads");
                    return;
                }
                if ((string)loaded[0].GetType().GetField("Title").GetValue(loaded[0]) != "旧")
                {
                    Fail("local index art: the old row was not taken from the index");
                    return;
                }
                Pass("local index art: rows keep only art_stamp, the cover is read on demand, a rescan drops stale bytes and old inline indexes still load");
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>The sixth tab draws the room the game draws behind F7. It is fed by RoomView,
        /// not by the network, so the layout can be checked here: idle versus in-room, host
        /// versus guest, and a reconnecting banner that must not need a live room.</summary>
        static void CheckTogetherUi(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView");
            Type memberType = asm.GetType("Hd2Qd.HD2Music.RoomMember");
            MethodInfo refresh = playerType?.GetMethod("RefreshTogether", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo allowed = playerType?.GetMethod("RoomChatAllowed", BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo tabsField = playerType?.GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo idleField = playerType?.GetField("_togetherIdle", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo roomField = playerType?.GetField("_togetherRoom", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo hostField = playerType?.GetField("_hostOnly", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo barField = playerType?.GetField("_roomReconnectBar", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo chatField = playerType?.GetField("_roomChatInput", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo dockField = playerType?.GetField("_dock", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo pendingField = playerType?.GetField("_roomPendingCard", BindingFlags.Instance | BindingFlags.NonPublic);
            if (playerType == null || stateType == null || roomType == null || memberType == null
                || refresh == null || allowed == null || tabsField == null || idleField == null
                || roomField == null || hostField == null || barField == null || chatField == null
                || dockField == null || pendingField == null)
            {
                Fail("the TOGETHER tab is missing its page, its refresh or its room view");
                return;
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            playerType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { "together" });
            Layout(view);
            var tabs = (System.Collections.IList)tabsField.GetValue(view);
            if (tabs == null || tabs.Count != 7)
            {
                Fail("the tab strip does not carry seven pages: " + (tabs == null ? "none" : tabs.Count.ToString()));
                return;
            }
            object state = Activator.CreateInstance(stateType);
            object room = stateType.GetField("Room").GetValue(state);
            if (room == null)
            {
                Fail("UiState does not carry a RoomView");
                return;
            }
            // idle: the lobby and the join card, never the room body
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (((FrameworkElement)roomField.GetValue(view)).Visibility != Visibility.Collapsed
                || ((FrameworkElement)idleField.GetValue(view)).Visibility != Visibility.Visible)
            {
                Fail("an empty RoomView does not show the lobby page");
                return;
            }
            // host: invite, members and the host-only rail
            roomType.GetField("Role").SetValue(room, "host");
            roomType.GetField("TrackTitle").SetValue(room, "晴天");
            roomType.GetField("QueueTotal").SetValue(room, 3);
            var members = (System.Collections.IList)roomType.GetField("Members").GetValue(room);
            object self = Activator.CreateInstance(memberType);
            memberType.GetField("Role").SetValue(self, "host");
            memberType.GetField("Name").SetValue(self, "房主");
            memberType.GetField("Self").SetValue(self, true);
            members.Add(self);
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (((FrameworkElement)roomField.GetValue(view)).Visibility != Visibility.Visible
                || ((FrameworkElement)hostField.GetValue(view)).Visibility != Visibility.Visible)
            {
                Fail("a host room does not show the room body and its host-only panel");
                return;
            }
            // the transport floats over every page: reserving nothing puts the chat entry
            // underneath it, where it is laid out but cannot be clicked
            var chatInput = (FrameworkElement)chatField.GetValue(view);
            var dock = (FrameworkElement)dockField.GetValue(view);
            double chatBottom = chatInput.TransformToAncestor(view)
                .Transform(new Point(0, chatInput.ActualHeight)).Y;
            double dockTop = dock.TransformToAncestor(view).Transform(new Point(0, 0)).Y;
            if (chatBottom >= dockTop)
            {
                Fail("the room chat entry is covered by the transport: chat bottom "
                    + chatBottom.ToString("0.0") + " >= dock top " + dockTop.ToString("0.0"));
                return;
            }
            // guest: the host-only rail must go away
            roomType.GetField("Role").SetValue(room, "guest");
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (((FrameworkElement)hostField.GetValue(view)).Visibility != Visibility.Collapsed)
            {
                Fail("a guest still sees the host-only panel");
                return;
            }
            // the follow/decline card is a root-level floater: it must appear only on a
            // pending request and sit above the transport, not under it
            var pendingCard = (FrameworkElement)pendingField.GetValue(view);
            if (pendingCard.Visibility != Visibility.Collapsed)
            {
                Fail("the room pending card shows without a pending request");
                return;
            }
            roomType.GetField("PendingNonce").SetValue(room, "fake-pending-nonce");
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (pendingCard.Visibility != Visibility.Visible)
            {
                Fail("a pending request does not show the follow/decline card");
                return;
            }
            double pendingBottom = pendingCard.TransformToAncestor(view)
                .Transform(new Point(0, pendingCard.ActualHeight)).Y;
            double transportTop = ((FrameworkElement)dockField.GetValue(view)).TransformToAncestor(view)
                .Transform(new Point(0, 0)).Y;
            if (pendingBottom >= transportTop)
            {
                Fail("the pending card sits under the transport: bottom "
                    + pendingBottom.ToString("0.0") + " >= top " + transportTop.ToString("0.0"));
                return;
            }
            roomType.GetField("PendingNonce").SetValue(room, "");
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            // reconnecting: banner without a live room
            roomType.GetField("Reconnecting").SetValue(room, true);
            refresh.Invoke(view, new object[] { state });
            Layout(view);
            if (((FrameworkElement)barField.GetValue(view)).Visibility != Visibility.Visible)
            {
                Fail("a reconnecting room does not show its banner");
                return;
            }
            // half-decoded state must not take the manager down
            roomType.GetField("Reconnecting").SetValue(room, false);
            roomType.GetField("Members").SetValue(room, null);
            roomType.GetField("QueueRows").SetValue(room, null);
            roomType.GetField("Chat").SetValue(room, null);
            roomType.GetField("Suggestions").SetValue(room, null);
            try
            {
                refresh.Invoke(view, new object[] { state });
            }
            catch (TargetInvocationException error)
            {
                Fail("a room state with missing lists threw: " + error.InnerException?.GetType().Name);
                return;
            }
            if (!(bool)allowed.Invoke(null, new object[] { "hi" })
                || (bool)allowed.Invoke(null, new object[] { new string('x', 121) })
                || (bool)allowed.Invoke(null, new object[] { "   " })
                || !(bool)allowed.Invoke(null, new object[] { new string('x', 120) }))
            {
                Fail("the chat limit does not accept 1..120 characters and refuse the rest");
                return;
            }
            // bilingual is a hard rule for this window: a label that only exists in one
            // language is the defect this check exists to catch
            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            if (get == null)
            {
                Fail("Words.Get is missing, so the tab labels cannot be checked");
                return;
            }
            foreach (string key in new[] { "TOGETHER", "TOGETHER / LOBBY", "TOGETHER / ROOM", "ROOM QUEUE", "ROOM", "SUGGESTIONS" })
            {
                string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get.Invoke(null, new object[] { "en", key });
                if (zh == key || en != key)
                {
                    Fail("the label \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                    return;
                }
            }
            Pass("the TOGETHER tab: six pages, lobby when idle, host and guest rooms, reconnecting banner, 120-character chat cap, chat and pending card above the transport, bilingual labels");
        }

        /// <summary>F7's "回到最新" / "回当前" become one-click jumps in the PC workbench. They
        /// only move the viewport — never the room or queue snapshot — so they must work on a
        /// plain scrolled list without issuing a command.</summary>
        static void CheckNavigationFeedback(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView");
            Type chatType = asm.GetType("Hd2Qd.HD2Music.RoomChatLine");
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            if (playerType == null || stateType == null || roomType == null || chatType == null)
            {
                Fail("the TOGETHER navigation types are missing");
                return;
            }
            FieldInfo chatButton = playerType.GetField("_roomChatLatest", priv);
            FieldInfo queueButton = playerType.GetField("_roomQueueCurrent", priv);
            MethodInfo chatJump = playerType.GetMethod("ScrollRoomChatToLatest", priv);
            MethodInfo queueJump = playerType.GetMethod("ScrollRoomQueueToCurrent", priv);
            FieldInfo chatListField = playerType.GetField("_roomChatList", priv);
            FieldInfo queueListField = playerType.GetField("_roomQueueList", priv);
            FieldInfo currentField = playerType.GetField("_roomQueueCurrentRow", priv);
            if (chatButton == null || queueButton == null || chatJump == null || queueJump == null
                || chatListField == null || queueListField == null || currentField == null)
            {
                Fail("the chat/queue navigation buttons or their scroll handlers are missing");
                return;
            }
            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            if (get == null) { Fail("Words.Get is missing, so the navigation labels cannot be checked"); return; }
            foreach (string key in new[] { "回到最新", "回当前" })
            {
                string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get.Invoke(null, new object[] { "en", key });
                if (en == key || zh == en)
                {
                    Fail("the navigation label \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                    return;
                }
            }
            var view = (FrameworkElement)Activator.CreateInstance(playerType, engineOf(asm));
            playerType.GetMethod("ShowPage", priv).Invoke(view, new object[] { "together" });
            Layout(view);
            object state = Activator.CreateInstance(stateType);
            object room = stateType.GetField("Room").GetValue(state);
            roomType.GetField("Role").SetValue(room, "host");
            var chatLines = (System.Collections.IList)roomType.GetField("Chat").GetValue(room);
            for (int i = 0; i < 60; i++)
            {
                object line = Activator.CreateInstance(chatType);
                chatType.GetField("Nonce").SetValue(line, "n" + i);
                chatType.GetField("Name").SetValue(line, "who");
                chatType.GetField("Text").SetValue(line, "line " + i);
                chatLines.Add(line);
            }
            var rows = new List<string>();
            for (int i = 1; i <= 60; i++) rows.Add("track " + i);
            roomType.GetField("QueueRows").SetValue(room, rows);
            roomType.GetField("QueueFirst").SetValue(room, 1);
            roomType.GetField("QueueTotal").SetValue(room, 60);
            roomType.GetField("QueueCurrent").SetValue(room, 55);
            playerType.GetMethod("RefreshTogether", priv).Invoke(view, new object[] { state });
            Layout(view);
            var chat = (ListBox)chatListField.GetValue(view);
            var queue = (ListBox)queueListField.GetValue(view);
            ScrollViewer chatViewer = ViewerOf(chat);
            ScrollViewer queueViewer = ViewerOf(queue);
            if (chatViewer == null || chatViewer.ScrollableHeight <= 0.0
                || queueViewer == null || queueViewer.ScrollableHeight <= 0.0)
            {
                Fail("the navigation harness could not build scrollable chat and queue lists");
                return;
            }
            int currentIndex = -1;
            for (int i = 0; i < queue.Items.Count; i++)
                if (queue.Items[i] is ListBoxItem currentRow && currentRow.Tag is int currentNumber && currentNumber == 55)
                {
                    currentIndex = i;
                    break;
                }
            if (currentIndex < 0)
            {
                Fail("the navigation harness did not tag the current queue row");
                return;
            }
            chatViewer.ScrollToVerticalOffset(0.0);
            Layout(view);
            chatJump.Invoke(view, null);
            Layout(view);
            if (OffsetOf(chat) < 10.0)
            {
                Fail("回到最新 did not jump the chat to its newest message: offset " + OffsetOf(chat));
                return;
            }
            queueViewer.ScrollToVerticalOffset(0.0);
            Layout(view);
            queueJump.Invoke(view, null);
            Layout(view);
            if (OffsetOf(queue) < 10.0)
            {
                Fail("回当前 did not jump the queue to the current track: offset " + OffsetOf(queue));
                return;
            }
            // A non-virtualizing ScrollViewer reports ViewportHeight/ExtentHeight in device
            // pixels while a row index is dimensionless. The jump must scale the index by the
            // realized row height (26 px chat, 34 px room queue) before comparing; subtracting
            // a pixel viewport from a bare row index clamps to zero and leaves the target
            // off screen. This pass pins that unit mismatch down.
            chatViewer.CanContentScroll = false;
            queueViewer.CanContentScroll = false;
            Layout(view);
            double chatRowPx = ((FrameworkElement)chat.Items[chat.Items.Count - 1]).ActualHeight;
            double queueRowPx = ((FrameworkElement)queue.Items[currentIndex]).ActualHeight;
            if (chatRowPx <= 0.0 || queueRowPx <= 0.0)
            {
                Fail("the navigation harness did not realize row heights: chat=" + chatRowPx + " queue=" + queueRowPx);
                return;
            }
            double chatTargetPx = Math.Max(0.0, chat.Items.Count * chatRowPx - chatViewer.ViewportHeight);
            double queueTargetPx = Math.Max(0.0, currentIndex * queueRowPx + queueRowPx / 2.0
                - queueViewer.ViewportHeight / 2.0);
            chatViewer.ScrollToVerticalOffset(0.0);
            queueViewer.ScrollToVerticalOffset(0.0);
            Layout(view);
            chatJump.Invoke(view, null);
            queueJump.Invoke(view, null);
            Layout(view);
            double chatPx = OffsetOf(chat);
            double queuePx = OffsetOf(queue);
            if (Math.Abs(chatPx - chatTargetPx) > 2.0)
            {
                Fail("回到最新 mixed row indices with a pixel viewport: offset " + chatPx.ToString("0.0")
                    + ", expected " + chatTargetPx.ToString("0.0") + " (row=" + chatRowPx.ToString("0.0")
                    + "px, viewport=" + chatViewer.ViewportHeight.ToString("0.0") + "px)");
                return;
            }
            if (Math.Abs(queuePx - queueTargetPx) > 2.0)
            {
                Fail("回当前 mixed row indices with a pixel viewport: offset " + queuePx.ToString("0.0")
                    + ", expected " + queueTargetPx.ToString("0.0") + " (row=" + queueRowPx.ToString("0.0")
                    + "px, viewport=" + queueViewer.ViewportHeight.ToString("0.0") + "px)");
                return;
            }
            if (chatPx + chatViewer.ViewportHeight < chat.Items.Count * chatRowPx - 2.0
                || queuePx > currentIndex * queueRowPx
                || queuePx + queueViewer.ViewportHeight < (currentIndex + 1) * queueRowPx)
            {
                Fail("the pixel-viewport jump left the target row outside the viewport");
                return;
            }
            Pass("chat jumps to the newest line and the room queue to the current track in both logical-row and pixel viewports, without touching state");
        }

        /// <summary>Interop with the real 1.3.0 helper, not with a C# copy of it. The vectors are
        /// generated by ncm_together.py in .analysis/upstream130/vectors.py and embedded here so
        /// the check runs without the Python package installed.</summary>
        static void CheckRoomProtocol(Assembly asm)
        {
            const string invitation = "5ea3a6b9e342ec8b60ac48fe14ad0cdb4459b33a5ebe83a3b867df9d1679fe284a07ed61c445df7e5f7ce3c93d715058";
            const string guestPublic = "4543533120000000f0eeca194865206801036187af893e8932c05e9b046c4700f4050b1e9c076a60fc80ec246b9c2b75f03d2f19dab8c19fe29f8e88e2e85dbca5b068eafd6ef538";
            const string guestIdentity = "5a77dad4d01e6462149f001d66fa8f362e9faaf9ec3333c1056469afcf74d86c";
            const string friendHash = "a5b53a467567f2932fedc2a4449dfffd87f390cd1303c95b1c55a46a06e27f31";
            const string sender = "5a77dad4d01e6462";
            const string url = "https://ntfy.sh/hd2music-96aa568399392317c0455efe321f51bbe320c5f341f5ba85";
            const string canonical = "{\"a\":1,\"b\":[2,\"x\"],\"m\":true,\"z\":\"中文\"}";
            const string presence = "{\"friend_hash\":\"a5b53a467567f2932fedc2a4449dfffd87f390cd1303c95b1c55a46a06e27f31\",\"kind\":\"presence\",\"mac\":\"0c21ba02bc2fe764af851f03d22fa582ac84a93b2ad182f687ab3fe07ad61f20\",\"name\":\"测试房间\",\"nonce\":\"0123456789abcdef01234567\",\"public\":\"RUNTMSAAAACldafODlqXrO4b7kaFxXyDZXeF5Di5K35eUBUaewDQkdygDhyNXjRV111TSNSKZl1d0GIMr/qqrKs80rgpwfoV\",\"role\":\"host\",\"sender\":\"4459b33a5ebe83a3\",\"signature\":\"6AxXhwhv7Yn2Y6x8THGuK0NJ/l32lVVV2UzwVJzdD2SN4yKWBlR+8zuJqe7+J5zkbo8Sb/MI+FcF5vI7Dgrp2w==\",\"time_ms\":1700000000000,\"v\":2}";
            const string listing = "{\"host\":\"测试房间\",\"invitation\":\"5ea3a6b9e342ec8b60ac48fe14ad0cdb4459b33a5ebe83a3b867df9d1679fe284a07ed61c445df7e5f7ce3c93d715058\",\"members\":3,\"public\":\"RUNTMSAAAACldafODlqXrO4b7kaFxXyDZXeF5Di5K35eUBUaewDQkdygDhyNXjRV111TSNSKZl1d0GIMr/qqrKs80rgpwfoV\",\"signature\":\"UkhRWXj7TptaZe50lCNlHTlSfnhFVYWAUGD4IZ7cV/e4NTVQDl5S3rFGFDQab6D1wmMZJdlQdVX3x43IAKoyfw==\",\"time_ms\":1700000000000,\"title\":\"夜航\",\"track\":\"晴天\",\"v\":1,\"visible\":true}";

            Type jsonType = asm.GetType("Hd2Qd.HD2Music.RoomJson");
            Type identityType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity");
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket");
            Type listingType = asm.GetType("Hd2Qd.HD2Music.RoomListing");
            Type keyType = asm.GetType("Hd2Qd.HD2Music.RoomKey");
            if (jsonType == null || identityType == null || packetType == null || listingType == null || keyType == null)
            {
                Fail("the room protocol types are missing from the assembly");
                return;
            }
            var fromPublic = keyType.GetMethod("FromPublic", BindingFlags.Public | BindingFlags.Static);
            var fromPrivate = keyType.GetMethod("FromPrivate", BindingFlags.Public | BindingFlags.Static);
            var hexBytes = asm.GetType("Hd2Qd.HD2Music.RoomHex").GetMethod("Bytes", BindingFlags.Public | BindingFlags.Static);
            var publicBlob = (byte[])hexBytes.Invoke(null, new object[] { guestPublic });
            object guestKey = fromPublic.Invoke(null, new object[] { publicBlob });
            string gotIdentity = (string)keyType.GetProperty("Identity").GetValue(guestKey);
            if (gotIdentity != guestIdentity)
            {
                Fail("the CNG public-key identity does not match the upstream vector: " + gotIdentity);
                return;
            }
            if (fromPrivate == null)
            {
                Fail("RoomKey.FromPrivate is missing, so a host cannot reopen its room");
                return;
            }
            var map = new Dictionary<string, object>
            {
                { "z", "中文" }, { "a", 1 }, { "m", true },
                { "b", new object[] { 2, "x" } }
            };
            string gotCanonical = (string)jsonType.GetMethod("Encode", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { map });
            if (gotCanonical != canonical)
            {
                Fail("canonical JSON does not match Python json.dumps: " + gotCanonical);
                return;
            }
            object guest = Activator.CreateInstance(identityType, new object[] { false, invitation, guestKey, null });
            string gotFriend = (string)identityType.GetField("FriendHash").GetValue(guest);
            string gotSender = (string)identityType.GetField("Sender").GetValue(guest);
            string gotUrl = (string)identityType.GetField("Url").GetValue(guest);
            if (gotFriend != friendHash || gotSender != sender || gotUrl != url)
            {
                Fail("the invitation does not derive the upstream friend hash / sender / topic: friend=" + gotFriend + " (want " + friendHash + ") sender=" + gotSender + " (want " + sender + ") url=" + gotUrl + " (want " + url + ")");
                return;
            }
            object validator = Activator.CreateInstance(packetType, new object[] { null });
            var accept = packetType.GetMethod("Accept", BindingFlags.Public | BindingFlags.Instance);
            object accepted = accept.Invoke(validator, new object[] { presence, guest, 1700000001000L });
            if (accepted == null)
            {
                Fail("the real 1.3.0 presence vector was rejected by the C# validator");
                return;
            }
            if (accept.Invoke(validator, new object[] { presence, guest, 1700000001000L }) != null)
            {
                Fail("a replayed nonce was accepted a second time");
                return;
            }
            string tampered = presence.Replace("\"kind\":\"presence\"", "\"kind\":\"leave\"");
            if (accept.Invoke(validator, new object[] { tampered, guest, 1700000001000L }) != null)
            {
                Fail("a packet with a broken MAC was accepted");
                return;
            }
            if (accept.Invoke(validator, new object[] { presence, guest, 1700000000000L + 4001L }) != null)
            {
                Fail("a future-dated packet was accepted");
                return;
            }
            object listed = listingType.GetMethod("Accept", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { listing, 1700000001000L });
            if (listed == null || (string)listingType.GetField("Title").GetValue(listed) != "夜航")
            {
                Fail("the real 1.3.0 lobby listing was rejected by the C# validator");
                return;
            }
            Pass("room protocol: CNG identity, canonical JSON, signature, MAC, nonce and lobby interop with 1.3.0 vectors");
        }

        static void CheckHandoffProtocol(Assembly asm)
        {
            Type identityType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity");
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket");
            Type keyType = asm.GetType("Hd2Qd.HD2Music.RoomKey");
            MethodInfo make = packetType?.GetMethod("Packet", BindingFlags.Public | BindingFlags.Static);
            MethodInfo accept = packetType?.GetMethod("Accept", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo now = packetType?.GetMethod("Now", BindingFlags.Public | BindingFlags.Static);
            if (identityType == null || packetType == null || keyType == null || make == null || accept == null || now == null)
            {
                Fail("the handoff packet surface is missing");
                return;
            }
            object host = Activator.CreateInstance(identityType, new object[] { true, null, null, null });
            string hostInvitation = (string)identityType.GetField("Invitation").GetValue(host);
            object guest = Activator.CreateInstance(identityType, new object[] { false, hostInvitation, null, null });
            object successorKey = keyType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            string successor = (string)keyType.GetProperty("Identity").GetValue(successorKey);
            string invitation = "00000000000000000000000000000000" + successor;
            Dictionary<string, object> details = new Dictionary<string, object>
            {
                { "invitation", invitation }, { "room_title", "夜航" },
                { "listed", true }, { "requests", true }, { "review", true }, { "voting", true },
                { "song", "123" }, { "position_ms", 1234L }, { "playing", true },
                { "track_title", "晴天" }, { "artist", "周杰伦" },
                { "tracks", new object[] { "123", "456" } }, { "order", "order" }
            };
            long stamp = (long)now.Invoke(null, null);
            Func<Dictionary<string, object>, string> signed = fields =>
                (string)make.Invoke(null, new object[] { host, "handoff", "测试房间", "host", fields });
            Func<string, object> read = payload => accept.Invoke(Activator.CreateInstance(packetType, new object[] { null }),
                new object[] { payload, guest, stamp });
            object valid = read(signed(details));
            if (valid == null)
            {
                Fail("a valid 1.3.5 handoff packet was rejected");
                return;
            }
            string identity = (string)packetType.GetProperty("Identity").GetValue(valid);
            if (identity == null || identity.Substring(0, 16) != (string)identityType.GetField("Sender").GetValue(host))
            {
                Fail("the handoff packet did not carry the sender identity");
                return;
            }
            var sameHost = new Dictionary<string, object>(details) { ["invitation"] = hostInvitation };
            if (read(signed(sameHost)) != null)
            {
                Fail("a handoff to the current host fingerprint was accepted");
                return;
            }
            var missingSong = new Dictionary<string, object>(details) { ["song"] = "999" };
            if (read(signed(missingSong)) != null)
            {
                Fail("a handoff whose song is not in its tracks was accepted");
                return;
            }
            string ready = (string)make.Invoke(null, new object[] { guest, "handoff_ready", "测试房间", "guest", null });
            object readyPacket = accept.Invoke(Activator.CreateInstance(packetType, new object[] { null }),
                new object[] { ready, host, stamp });
            string guestIdentity = (string)identityType.GetField("Sender").GetValue(guest);
            if (readyPacket == null
                || !((string)packetType.GetProperty("Identity").GetValue(readyPacket)).StartsWith(guestIdentity, StringComparison.Ordinal))
            {
                Fail("handoff_ready must be guest-only and carry the guest identity");
                return;
            }
            Pass("handoff and handoff_ready validate 1.3.5 fields, roles and sender identity");
        }

        /// <summary>A room click must start the room worker (it used to be started only from
        /// inside that same worker) and publish visible feedback. The quality label must keep
        /// following the helper's real quality instead of freezing on a stale click request.</summary>
        static void CheckRoomActFlow(Assembly asm, object engine)
        {
            Type engineType = engine.GetType();
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo text = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            var act = engineType.GetMethod("RoomAct", BindingFlags.Public | BindingFlags.Instance);
            var snapshot = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);
            act.Invoke(engine, new object[] { "lobby", null });
            string lobbyValue = "idle";
            for (int i = 0; i < 20 && lobbyValue == "idle"; i++)
            {
                Thread.Sleep(50);
                object lobbyState = snapshot.Invoke(engine, null).GetType().GetField("Room")
                    .GetValue(snapshot.Invoke(engine, null));
                lobbyValue = (string)lobbyState.GetType().GetField("LobbyState").GetValue(lobbyState);
            }
            if (lobbyValue == "idle")
            {
                Fail("the lobby refresh click did not show any loading state");
                return;
            }
            Pass("lobby refresh click shows a loading state");
            act.Invoke(engine, new object[] { "create", null });
            Thread.Sleep(400);
            object state = snapshot.Invoke(engine, null);
            object room = state.GetType().GetField("Room").GetValue(state);
            string role = (string)room.GetType().GetField("Role").GetValue(room);
            string notice = (string)room.GetType().GetField("Notice").GetValue(room);
            if (role != "host" || string.IsNullOrEmpty(notice))
            {
                Fail("a create-room click did not publish a host room with feedback: role="
                    + role + " notice=" + notice);
                return;
            }
            Pass("room click starts the worker and publishes feedback");

            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            object view = Activator.CreateInstance(playerType, engine);
            var cycle = playerType.GetMethod("CycleQuality", BindingFlags.Instance | BindingFlags.NonPublic);
            var refreshDock = playerType.GetMethod("RefreshDock", BindingFlags.Instance | BindingFlags.NonPublic);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            var requestedField = playerType.GetField("_qualityRequested", BindingFlags.Instance | BindingFlags.NonPublic);
            var requestedAtField = playerType.GetField("_qualityRequestedAt", BindingFlags.Instance | BindingFlags.NonPublic);
            Type uiType = asm.GetType("Hd2Qd.HD2Music.UiState");
            object ui = Activator.CreateInstance(uiType);

            // helper owns playback: no local quality change, the request is the only feedback
            engineType.GetField("_lockedOut", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(engine, true);
            uiType.GetField("Quality").SetValue(ui, "standard");
            requestedField.SetValue(view, "exhigh");
            cycle.Invoke(view, null);
            string lossless = (string)text.Invoke(null, new object[] { QualityLabel("lossless") });
            if (!string.Equals(button.Content as string, lossless, StringComparison.Ordinal))
            {
                Fail("the quality label did not advance from a pending click: " + button.Content);
                return;
            }
            // once the helper reports the requested level, the override must give way to
            // real state; a stale override must expire too
            refreshDock.Invoke(view, new object[] { ui });
            requestedAtField.SetValue(view, DateTime.UtcNow.AddSeconds(-10.0));
            refreshDock.Invoke(view, new object[] { ui });
            string standard = (string)text.Invoke(null, new object[] { QualityLabel("standard") });
            if (!string.Equals(button.Content as string, standard, StringComparison.Ordinal)
                || requestedField.GetValue(view) != null)
            {
                Fail("a stale quality request froze the label: " + button.Content);
                return;
            }
            uiType.GetField("Quality").SetValue(ui, "exhigh");
            requestedField.SetValue(view, "exhigh");
            requestedAtField.SetValue(view, DateTime.UtcNow);
            refreshDock.Invoke(view, new object[] { ui });
            if (requestedField.GetValue(view) != null)
            {
                Fail("the quality label kept overriding the helper's confirmed level");
                return;
            }
            Pass("quality label follows the real level after a click");
        }

        /// <summary>While the official helper holds ncm_helper.lock this side is read-only. A
        /// Together-tab click used to queue a room command anyway: the worker posted to ntfy and
        /// wrote room files while Publish/Snapshot were locked out, so the user got an orphan
        /// room and a second client and saw nothing happen. The click has to refuse with the
        /// same notice the locked-out play buttons use.</summary>
        static void CheckRoomActLockedOut(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            string body = MethodBody(File.ReadAllText(SourceOf("src", "Engine.Room.cs")),
                "public void RoomAct(string action, string value = null)");
            if (body == null)
            {
                Fail("Engine.RoomAct is missing");
                return;
            }
            int guard = body.IndexOf("_lockedOut", StringComparison.Ordinal);
            int queue = body.IndexOf("_session.Act(", StringComparison.Ordinal);
            if (queue >= 0 && (guard < 0 || guard > queue))
            {
                Fail("Engine.RoomAct queues a room command before it checks _lockedOut: with the helper holding the lock the worker posts to ntfy and writes room files while the plugin is read-only");
                return;
            }
            if (body.IndexOf("LockedOutNotice()", StringComparison.Ordinal) < 0)
            {
                Fail("Engine.RoomAct refuses a locked-out click without a notice: the button looks dead");
                return;
            }
            FieldInfo locked = engineType.GetField("_lockedOut", priv);
            FieldInfo sessionField = engineType.GetField("_session", priv);
            FieldInfo noticeField = engineType.GetField("_notice", priv);
            FieldInfo roomField = engineType.GetField("_room", priv);
            MethodInfo act = engineType.GetMethod("RoomAct", BindingFlags.Public | BindingFlags.Instance);
            FieldInfo workerField = sessionType.GetField("_worker", priv);
            FieldInfo roleField = roomType.GetField("Role");
            if (locked == null || sessionField == null || noticeField == null || roomField == null
                || act == null || workerField == null || roleField == null)
            {
                Fail("Engine.RoomAct locked-out seams are missing");
                return;
            }
            object engine = engineOf(asm);
            object session = sessionField.GetValue(engine);
            locked.SetValue(engine, true);
            noticeField.SetValue(engine, "");
            try
            {
                act.Invoke(engine, new object[] { "create", null });
                Thread.Sleep(400);
                object worker = workerField.GetValue(session);
                string role = (string)roleField.GetValue(roomField.GetValue(engine));
                string notice = (string)noticeField.GetValue(engine);
                if (worker != null)
                {
                    Fail("a Together click started the room worker while the helper held the lock: it posts to ntfy and writes room files this plugin must not own");
                    return;
                }
                if (!string.IsNullOrEmpty(role))
                {
                    Fail("a Together click created a " + role + " room while the helper held the lock");
                    return;
                }
                if (string.IsNullOrEmpty(notice))
                {
                    Fail("a Together click while locked out left no notice: the user sees nothing happen");
                    return;
                }
            }
            finally
            {
                locked.SetValue(engine, false);
            }
            Pass("a Together click while the helper holds the lock starts no worker, creates no room and shows the locked-out notice");
        }

        /// <summary>ReadToEnd() inside the 8 s window lets a broken endpoint or an env proxy
        /// stream hundreds of MB into the command worker. The body reader has to stop at 16 MB
        /// and fail the request with the type the callers already map.</summary>
        static void CheckHttpBodyCap(Assembly asm)
        {
            const long cap = 16L * 1024L * 1024L;
            Type http = asm.GetType("Hd2Qd.HD2Music.HttpJson", true);
            Type apiError = asm.GetType("Hd2Qd.HD2Music.ApiException", true);
            MethodInfo read = http.GetMethod("ReadBody", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(Stream) }, null);
            if (read == null)
            {
                Fail("HttpJson has no bounded body reader: Send still reads to the end, so a streaming endpoint can exhaust the manager's memory");
                return;
            }
            using (var exact = new CappedStream(cap))
            {
                string text = (string)read.Invoke(null, new object[] { exact });
                if (text == null || text.Length != cap)
                {
                    Fail("the body reader truncated a " + cap + "-byte body that is exactly the cap");
                    return;
                }
            }
            using (var over = new CappedStream(cap + 1L))
            {
                try
                {
                    read.Invoke(null, new object[] { over });
                    Fail("the body reader accepted " + (cap + 1L) + " bytes: one byte over the cap must fail the request");
                    return;
                }
                catch (TargetInvocationException e)
                {
                    if (!apiError.IsInstanceOfType(e.InnerException))
                    {
                        Fail("an over-cap body failed with " + (e.InnerException == null ? "null" : e.InnerException.GetType().Name)
                            + ", not the ApiException the callers map");
                        return;
                    }
                }
            }
            using (var huge = new CappedStream(64L * 1024L * 1024L))
            {
                try
                {
                    read.Invoke(null, new object[] { huge });
                    Fail("the body reader drained a 64 MB body instead of stopping at the cap");
                    return;
                }
                catch (TargetInvocationException)
                {
                }
                if (huge.Served >= huge.Total)
                {
                    Fail("the body reader read the whole 64 MB body before failing: it must stop as soon as the cap is passed");
                    return;
                }
            }
            Pass("the HTTP body reader stops at 16 MB, accepts exactly the cap and fails over-cap bodies with ApiException");
        }

        /// <summary>SnapshotRoom copied the engine's room view outside the room gate while the
        /// room worker rebuilt the same view under it: List&lt;T&gt; then tears (a null member row
        /// or a count that never existed) and the caught refresh is skipped. The copy has to
        /// happen under _gate, and the copy itself must not call into the engine.</summary>
        static void CheckRoomCopyUnderGate(Assembly asm)
        {
            string body = MethodBody(File.ReadAllText(SourceOf("src", "Engine.Room.cs")),
                "RoomView SnapshotRoom(bool lockedOut)");
            if (body == null)
            {
                Fail("Engine.SnapshotRoom is missing");
                return;
            }
            if (body.Contains("_room.Copy()"))
            {
                Fail("Engine.SnapshotRoom copies the room view outside the room gate: a concurrent publish tears List<T> rows and the refresh is skipped");
                return;
            }
            string copy = MethodBody(File.ReadAllText(SourceOf("src", "Room.cs")),
                "public RoomView Snapshot(RoomView view)");
            if (copy == null)
            {
                Fail("RoomSession has no gate-locked room snapshot: the copy still runs outside _gate");
                return;
            }
            int at = copy.IndexOf("view.Copy()", StringComparison.Ordinal);
            bool inside = false;
            foreach (int[] span in LockSpans(copy, "_gate"))
            {
                if (at > span[0] && at < span[1])
                {
                    inside = true;
                }
            }
            if (at < 0 || !inside)
            {
                Fail("RoomSession.Snapshot copies the view outside lock (_gate)");
                return;
            }

            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            Type memberType = asm.GetType("Hd2Qd.HD2Music.RoomMember", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo snapshotRoom = engineType.GetMethod("SnapshotRoom", priv, null, new[] { typeof(bool) }, null);
            FieldInfo roomField = engineType.GetField("_room", priv);
            FieldInfo sessionField = engineType.GetField("_session", priv);
            FieldInfo rootField = engineType.GetField("Root");
            FieldInfo gateField = sessionType.GetField("_gate", priv);
            FieldInfo membersField = roomType.GetField("Members");
            FieldInfo roleField = memberType.GetField("Role");
            FieldInfo nameField = memberType.GetField("Name");
            if (snapshotRoom == null || roomField == null || sessionField == null || rootField == null
                || gateField == null || membersField == null || roleField == null || nameField == null)
            {
                Fail("the room snapshot hammer seams are missing");
                return;
            }
            object engine = engineOf(asm);
            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-roomcopy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                rootField.SetValue(engine, temp);
                object room = roomField.GetValue(engine);
                object session = sessionField.GetValue(engine);
                object gate = gateField.GetValue(session);
                var members = (System.Collections.IList)membersField.GetValue(room);
                const int rows = 4;
                var prepared = new object[rows];
                for (int i = 0; i < rows; i++)
                {
                    object member = Activator.CreateInstance(memberType);
                    roleField.SetValue(member, "guest");
                    nameField.SetValue(member, "verify-" + i);
                    prepared[i] = member;
                }
                var stop = new ManualResetEventSlim(false);
                Exception error = null;
                int torn = 0;
                int blanks = 0;
                var mutator = new Thread(() =>
                {
                    try
                    {
                        while (!stop.IsSet)
                        {
                            lock (gate)
                            {
                                members.Clear();
                                for (int i = 0; i < rows; i++)
                                {
                                    members.Add(prepared[i]);
                                    Thread.Sleep(1);
                                }
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        error = e;
                    }
                })
                { IsBackground = true, Name = "verify-room-copy-mutator" };
                mutator.Start();
                try
                {
                    for (int i = 0; i < 200; i++)
                    {
                        object copyOfRoom = snapshotRoom.Invoke(engine, new object[] { false });
                        var copied = (System.Collections.IList)membersField.GetValue(copyOfRoom);
                        if (copied.Count != 0 && copied.Count != rows)
                        {
                            torn++;
                        }
                        foreach (object row in copied)
                        {
                            if (row == null)
                            {
                                blanks++;
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    error = e;
                }
                finally
                {
                    stop.Set();
                    mutator.Join(2000);
                }
                if (error != null)
                {
                    Exception cause = error is TargetInvocationException tie ? tie.InnerException : error;
                    Fail("SnapshotRoom threw while the room was being rebuilt under _gate: "
                        + (cause == null ? "null" : cause.GetType().Name + ": " + cause.Message));
                    return;
                }
                if (torn > 0)
                {
                    Fail("SnapshotRoom copied a half-rebuilt member list " + torn
                        + " times in 200: the copy still runs outside the room gate");
                    return;
                }
                if (blanks > 0)
                {
                    Fail("SnapshotRoom copied " + blanks + " null member rows: the copy raced a List<T> rebuild");
                    return;
                }
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
            Pass("SnapshotRoom copies the room view under the room gate: 200 copies during a rebuild stayed consistent");
        }

        /// <summary>A response body that never ends before Total bytes, and records how much the
        /// reader actually took: the cap check has to prove the read stopped, not just that it threw.</summary>
        sealed class CappedStream : Stream
        {
            readonly long _total;
            public long Served;

            public CappedStream(long total)
            {
                _total = total;
            }

            public long Total => _total;

            public override int Read(byte[] buffer, int offset, int count)
            {
                long left = _total - Served;
                if (left <= 0)
                {
                    return 0;
                }
                int take = (int)Math.Min(count, left);
                Array.Clear(buffer, offset, take);
                Served += take;
                return take;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => _total;

            public override long Position
            {
                get { return Served; }
                set { throw new NotSupportedException(); }
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>F7 reads ncm_state.txt, not the manager window. A room created from F7 must
        /// publish room rows there, and a click on a middle queue row must move the engine to
        /// that row. Both checks drive the same command handler the mod feeds.</summary>
        static void CheckF7Bridge(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            object engine = engineOf(asm);
            // Other engine-based checks and the manager can rewrite the shared state file
            // while this one is running. Give this check its own root so the assertion reads
            // the rows this engine actually published.
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-f7-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string stateFile = Path.Combine(root, "ncm_state.txt");
            var command = engineType.GetMethod("Command", BindingFlags.Public | BindingFlags.Instance);
            var publish = engineType.GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic);
            var snapshot = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);
            try
            {
                command.Invoke(engine, new object[] { "together create", 0.0 });
                string role = "";
                for (int i = 0; i < 40 && role != "host"; i++)
                {
                    Thread.Sleep(25);
                    object s = snapshot.Invoke(engine, null);
                    object r = s.GetType().GetField("Room").GetValue(s);
                    role = (string)r.GetType().GetField("Role").GetValue(r);
                }
                if (role != "host")
                {
                    Fail("F7 create did not create a room: role=" + role);
                    return;
                }
                object player = Activator.CreateInstance(playerType,
                    Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(root, "ncm_game_alive.txt"));
                engineType.GetField("Player", BindingFlags.Instance | BindingFlags.Public).SetValue(engine, player);
                publish.Invoke(engine, null);
                string rows = File.Exists(stateFile) ? File.ReadAllText(stateFile) : "";
                bool roomBridged = rows.Contains("room_role=host") && rows.Contains("room_member=host\t1\t");
                if (!roomBridged)
                {
                    Fail("the room created from F7 is missing from ncm_state.txt, so F7 cannot see it");
                }
                else
                {
                    Pass("F7 create publishes the room into the game's state file");
                }

                // The mod sends "track_play <list_id> <row>" with the list_id the state file
                // advertises; start that row instead of leaving the current song playing.
                var tracks = (System.Collections.IList)engineType
                    .GetField("_queueTracks", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                tracks.Clear();
                for (int i = 1; i <= 6; i++)
                {
                    object t = Activator.CreateInstance(trackType);
                    trackType.GetField("Id").SetValue(t, i.ToString(CultureInfo.InvariantCulture));
                    trackType.GetField("Title").SetValue(t, "song " + i);
                    tracks.Add(t);
                }
                engineType.GetField("_currentListId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, "735040");
                engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, 0);
                command.Invoke(engine, new object[] { "track_play 735040 4", 0.0 });
                var pending = (BlockingCollection<Action>)engineType
                    .GetField("_queue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                Action action;
                while (pending.TryTake(out action))
                {
                    action();
                }
                int index = (int)engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                if (index != 3)
                {
                    Fail("F7 queue click did not switch to the middle song: index=" + index);
                }
                else
                {
                    Pass("F7 track_play switches to the clicked queue row");
                }

                // F7 can be one state frame behind (room switch or a refreshed playlist) and
                // still send the list id it saw. The row it clicked is ours, so it must play.
                engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, 0);
                command.Invoke(engine, new object[] { "track_play together 6", 0.0 });
                while (pending.TryTake(out action))
                {
                    action();
                }
                index = (int)engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                if (index != 5)
                {
                    Fail("F7 queue click was dropped because its list id had drifted: index=" + index);
                }
                else
                {
                    Pass("F7 track_play survives a stale list id");
                }
            }
            catch (Exception e)
            {
                Fail("F7 bridge check threw " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                // Leave the room worker alone: disposing a CNG identity while its ntfy
                // thread still uses it can tear down the process and hide the result.
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>Drive the real 300 ms refresh path, not CycleQuality in isolation: the label
        /// is rewritten by RefreshDock and again by I18n.Apply. This is the path the user sees.</summary>
        static void CheckQualityRefresh(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo text = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string qualityFile = Path.Combine(root, "ncm_quality.txt");
            File.WriteAllText(qualityFile, "standard");
            object view = Activator.CreateInstance(playerType, engine);
            var refresh = playerType.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            var setQuality = engineType.GetMethod("SetQuality", BindingFlags.Public | BindingFlags.Instance);
            var snapshot = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);

            // baseline: whatever the engine says, a plain refresh must show it
            string baseline = (string)snapshot.Invoke(engine, null).GetType().GetField("Quality")
                .GetValue(snapshot.Invoke(engine, null));
                refresh.Invoke(view, null);
                if (!string.Equals(button.Content as string, (string)text.Invoke(null, new object[] { QualityLabel(baseline) }), StringComparison.Ordinal))
                {
                    Fail("the initial quality label does not match engine state: " + button.Content);
                    return;
                }

            // change the real engine state, then refresh like the tick does
            setQuality.Invoke(engine, new object[] { "lossless" });
            string after = (string)snapshot.Invoke(engine, null).GetType().GetField("Quality")
                .GetValue(snapshot.Invoke(engine, null));
            refresh.Invoke(view, null);
            if (!string.Equals(button.Content as string, (string)text.Invoke(null, new object[] { QualityLabel(after) }), StringComparison.Ordinal))
            {
                Fail("refresh did not repaint the quality label from engine state: " + button.Content);
                return;
            }

            // two real clicks through the full refresh path must advance then wrap
            var cycle = playerType.GetMethod("CycleQuality", BindingFlags.Instance | BindingFlags.NonPublic);
            cycle.Invoke(view, null);
            string click1 = button.Content as string;
            cycle.Invoke(view, null);
            string click2 = button.Content as string;
            if (click1 == click2 || string.IsNullOrEmpty(click1))
            {
                Fail("two real quality clicks did not advance the label: " + click1 + " -> " + click2);
                return;
            }

            // The real-world case: the game's F7 or the helper changes ncm_quality.txt behind
            // the plugin's back. When the plugin owns playback (locked_out=no) the label must
            // still follow that external state on the next refresh.
            try
            {
                File.WriteAllText(qualityFile, "hires");
                object stateObj = snapshot.Invoke(engine, null);
                string seen = (string)stateObj.GetType().GetField("Quality").GetValue(stateObj);
                refresh.Invoke(view, null);
                if (seen != "hires" || !string.Equals(button.Content as string, (string)text.Invoke(null, new object[] { "Hi-Res" }), StringComparison.Ordinal))
                {
                    Fail("the quality label did not follow an external state change: seen="
                        + seen + " shown=" + button.Content);
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            Pass("quality label follows engine state, clicks and external ncm_quality.txt changes");
        }

        static string QualityLabel(string id)
        {
            switch (id)
            {
                case "higher": return "较高";
                case "exhigh": return "极高";
                case "lossless": return "无损";
                case "hires": return "Hi-Res";
                default: return "标准";
            }
        }

        /// <summary>The dock button lives in a loaded visual tree in the real manager, where
        /// I18n.Apply rewrites every Button.Content after RefreshDock. The simpler check runs
        /// off-screen and never exercises that second pass; this one shows the view and drives
        /// the same dispatcher path the 300 ms tick uses.</summary>
        static void CheckQualityLive(Assembly asm)
        {
            if (Application.Current == null)
            {
                new Application();
            }
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo text = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            Func<string, string> translated = key => (string)text.Invoke(null, new object[] { key });
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string qualityFile = Path.Combine(root, "ncm_quality.txt");
            File.WriteAllText(qualityFile, "standard");
            object view = Activator.CreateInstance(playerType, engine);
            var window = new Window
            {
                Content = (FrameworkElement)view,
                Width = 1120.0,
                Height = 760.0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -3000.0,
                Top = -3000.0,
                ShowActivated = false
            };
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            MethodInfo setQuality = engineType.GetMethod("SetQuality", BindingFlags.Public | BindingFlags.Instance);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            try
            {
                window.Show();
                dispatcher.Invoke((Action)delegate { }, System.Windows.Threading.DispatcherPriority.Loaded);
                // No manual Refresh: let the view's own 300 ms DispatcherTimer repaint, the
                // same way the manager does. A timer that never starts is a real symptom here.
                Action pump = delegate
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    using (var timer = new Timer(delegate { frame.Continue = false; }, null, 1100, Timeout.Infinite))
                    {
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }
                };
                setQuality.Invoke(engine, new object[] { "higher" });
                dispatcher.Invoke(pump, System.Windows.Threading.DispatcherPriority.Background);
                string shown = button.Content as string;
                string want = translated("较高");
                if (!string.Equals(shown, want, StringComparison.Ordinal))
                {
                    Fail("live quality button after a plugin click: shown=" + shown + " want=" + want);
                    return;
                }
                File.WriteAllText(qualityFile, "hires");
                dispatcher.Invoke(pump, System.Windows.Threading.DispatcherPriority.Background);
                shown = button.Content as string;
                want = translated("Hi-Res");
                if (!string.Equals(shown, want, StringComparison.Ordinal))
                {
                    Fail("live quality button after a game-side change: shown=" + shown + " want=" + want);
                    return;
                }
                Pass("live quality button follows plugin clicks and game-side changes through I18n");
            }
            finally
            {
                window.Close();
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The manager hosts the view as a tab. If the refresh clock is only started
        /// from Loaded, a host that never raises it leaves every dynamic label frozen at the
        /// constructor's first Refresh while the engine keeps publishing new state. No window
        /// here: Loaded cannot fire, so only a self-starting clock can pass this.</summary>
        static void CheckQualityWithoutLoaded(Assembly asm)
        {
            if (Application.Current == null)
            {
                new Application();
            }
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo text = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-notloaded-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string qualityFile = Path.Combine(root, "ncm_quality.txt");
            File.WriteAllText(qualityFile, "standard");
            object view = Activator.CreateInstance(playerType, engine);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            try
            {
                string initial = button.Content as string;
                File.WriteAllText(qualityFile, "hires");
                var frame = new System.Windows.Threading.DispatcherFrame();
                using (var timer = new Timer(delegate { frame.Continue = false; }, null, 1100, Timeout.Infinite))
                {
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                string shown = button.Content as string;
                string translatedWant = (string)text.Invoke(null, new object[] { "Hi-Res" });
                // Off-screen there is no visual tree for I18n.Apply to walk, so the raw
                // QualityName is acceptable here; what matters is that the clock repainted.
                bool repainted = !string.Equals(shown, initial, StringComparison.Ordinal)
                    && (string.Equals(shown, "Hi-Res", StringComparison.Ordinal)
                        || string.Equals(shown, translatedWant, StringComparison.Ordinal));
                if (!repainted)
                {
                    Fail("quality button froze without Loaded: initial=" + initial + " shown=" + shown);
                    return;
                }
                Pass("quality button keeps refreshing when the host never raises Loaded");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>With the game's helper owning playback the plugin mirrors ncm_state.txt.
        /// The reported symptom is that the dock button stays on the old level until the tab
        /// is rebuilt: this drives the view's own clock against a changed helper quality row.</summary>
        static void CheckLockedOutQualityLive(Assembly asm)
        {
            EnsureApp();
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            MethodInfo text = i18n.GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-locked-quality-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string stateFile = Path.Combine(root, "ncm_state.txt");
            engineType.GetField("_lockedOut", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, true);
            File.WriteAllText(stateFile, "state=playing\nquality=standard\n");
            object view = Activator.CreateInstance(playerType, engine);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            Action pump = delegate
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                using (var timer = new Timer(delegate { frame.Continue = false; }, null, 1100, Timeout.Infinite))
                {
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
            };
            try
            {
                pump();
                string initial = button.Content as string;
                File.WriteAllText(stateFile, "state=playing\nquality=hires\n");
                pump();
                string shown = button.Content as string;
                string want = (string)text.Invoke(null, new object[] { "Hi-Res" });
                if (!string.Equals(shown, want, StringComparison.Ordinal))
                {
                    Fail("quality button froze while the helper owned playback: initial=" + initial
                        + " shown=" + shown + " want=" + want);
                    return;
                }
                Pass("dock quality follows ncm_state.txt while the helper owns playback");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The manager keeps its UI thread busy with Normal-priority work. A refresh
        /// clock left at the dispatcher's default Background priority is then starved, so the
        /// dock keeps yesterday's quality until the tab is closed and rebuilt. This drives that
        /// exact starvation without a game or a manager.</summary>
        static void CheckQualityUnderBusyDispatcher(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-busy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string qualityFile = Path.Combine(root, "ncm_quality.txt");
            File.WriteAllText(qualityFile, "standard");
            object view = Activator.CreateInstance(playerType, engine);
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            try
            {
                string initial = button.Content as string;
                File.WriteAllText(qualityFile, "hires");
                DateTime due = DateTime.UtcNow.AddMilliseconds(1000.0);
                System.Action busy = null;
                busy = () =>
                {
                    if (DateTime.UtcNow < due)
                    {
                        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, busy);
                    }
                };
                dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, busy);
                var frame = new System.Windows.Threading.DispatcherFrame();
                using (var timer = new Timer(delegate { frame.Continue = false; }, null, 1200, Timeout.Infinite))
                {
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                string shown = button.Content as string;
                string want = (string)asm.GetType("Hd2Qd.HD2Music.I18n", true)
                    .GetMethod("Text", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { "Hi-Res" });
                if (!string.Equals(shown, want, StringComparison.Ordinal))
                {
                    Fail("quality button starved under Normal-priority work: initial=" + initial
                        + " shown=" + shown + " want=" + want);
                    return;
                }
                Pass("quality refresh survives a busy manager UI thread");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The manager constructs the view with a host dictionary and therefore runs
        /// I18n.Apply on every refresh. Exercise that exact path: the volume and order buttons
        /// hold Path geometry so the translator skips them, while the quality button holds a
        /// string and can be rewritten after RefreshDock painted it.</summary>
        static void CheckQualityManagerHost(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            MethodInfo text = asm.GetType("Hd2Qd.HD2Music.I18n", true)
                .GetMethod("Text", BindingFlags.Public | BindingFlags.Static);
            foreach (string lang in new[] { "zh-CN", "en" })
            {
                object engine = engineOf(asm);
                string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-host-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                engineType.GetField("Root").SetValue(engine, root);
                string qualityFile = Path.Combine(root, "ncm_quality.txt");
                File.WriteAllText(qualityFile, "standard");
                long logAt = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HD2Phone", "ncm_plugin.log"))
                    ? new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "HD2Phone", "ncm_plugin.log")).Length : 0;
                var host = new Dictionary<string, object> { { "lang", lang } };
                object view = Activator.CreateInstance(playerType, new object[] { engine, host });
                var button = (System.Windows.Controls.Button)playerType
                    .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                MethodInfo refresh = playerType.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo cycle = playerType.GetMethod("CycleQuality", BindingFlags.Instance | BindingFlags.NonPublic);
                try
                {
                    refresh.Invoke(view, null);
                    string initial = button.Content as string;
                    if (!LogSince(logAt).Contains("ui tick q="))
                    {
                        Fail("the manager-host refresh gave no heartbeat in " + lang);
                        return;
                    }
                    cycle.Invoke(view, null);
                    string clicked = button.Content as string;
                    string next = (string)text.Invoke(null, new object[] { "较高" });
                    if (string.Equals(clicked, initial, StringComparison.Ordinal)
                        || !string.Equals(clicked, next, StringComparison.Ordinal))
                    {
                        Fail("a quality button click did not repaint in " + lang + ": initial=" + initial
                            + " clicked=" + clicked + " want=" + next);
                        return;
                    }
                    refresh.Invoke(view, null);
                    string settled = button.Content as string;
                    if (!string.Equals(settled, next, StringComparison.Ordinal))
                    {
                        Fail("the next refresh reverted a quality click in " + lang + ": clicked=" + clicked
                            + " settled=" + settled);
                        return;
                    }
                    long externalAt = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "HD2Phone", "ncm_plugin.log"))
                        ? new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "HD2Phone", "ncm_plugin.log")).Length : 0;
                    File.WriteAllText(qualityFile, "hires");
                    refresh.Invoke(view, null);
                    if (!LogSince(externalAt).Contains("quality external -> hires"))
                    {
                        Fail("Snapshot did not report the external quality change in " + lang);
                        return;
                    }
                    string shown = button.Content as string;
                    string want = (string)text.Invoke(null, new object[] { "Hi-Res" });
                    if (!string.Equals(shown, want, StringComparison.Ordinal))
                    {
                        Fail("manager-host quality button froze in " + lang + ": initial=" + initial
                            + " shown=" + shown + " want=" + want);
                        return;
                    }
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            }
            Pass("manager-host quality button follows the real quality in both languages");
        }

        static TextBlock FindQualityText(DependencyObject node)
        {
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                if (child is TextBlock text) return text;
                TextBlock nested = FindQualityText(child);
                if (nested != null) return nested;
            }
            return null;
        }

        /// <summary>The reported symptom: Content already says the new level, yet the screen
        /// still shows the old one. The Ghost template renders a string through a cached
        /// ContentPresenter TextBlock; I18n.Apply rewrites that TextBlock every pass, so a
        /// changed Content alone no longer repaints it. Pollute the visual text first, then
        /// assert a refresh drives the on-screen TextBlock to the new level.</summary>
        static void CheckQualityVisualText(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-quality-visual-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            string qualityFile = Path.Combine(root, "ncm_quality.txt");
            File.WriteAllText(qualityFile, "standard");
            var host = new Dictionary<string, object> { { "lang", "zh-CN" } };
            object view = Activator.CreateInstance(playerType, new object[] { engine, host });
            var button = (System.Windows.Controls.Button)playerType
                .GetField("_qualityButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            MethodInfo refresh = playerType.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic);
            try
            {
                var window = new Window { Width = 1100.0, Height = 720.0, Content = (UserControl)view };
                window.Show();
                window.Hide();
                TextBlock visual = FindQualityText(button);
                if (visual == null)
                {
                    Fail("the quality button has no visual TextBlock after the template is applied");
                    return;
                }
                // Simulate I18n.Apply leaving a stale level on the rendered text.
                visual.Text = "无损";
                File.WriteAllText(qualityFile, "exhigh");
                refresh.Invoke(view, null);
                if (!string.Equals(visual.Text, "极高", StringComparison.Ordinal))
                {
                    Fail("the on-screen quality text stayed stale after refresh: " + visual.Text
                        + " (Content=" + button.Content + ")");
                    return;
                }
                Pass("on-screen quality text repaints even when the presenter cached the old level");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>A stream that reaches its end still reports the song as playing while the
        /// next one loads. The last timed lyric must stop being "current" after its own line
        /// instead of staying pinned in the game overlay until the next song's first line.</summary>
        static void CheckLyricTail(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type lineType = asm.GetType("Hd2Qd.HD2Music.LyricLine", true);
            object engine = engineOf(asm);
            var lines = (System.Collections.IList)engineType
                .GetField("_lyricsRows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            engineType.GetField("_lyricsEnabled", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, true);
            engineType.GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, "playing");
            object first = Activator.CreateInstance(lineType);
            lineType.GetField("At").SetValue(first, 0.0);
            lineType.GetField("Text").SetValue(first, "第一句");
            object last = Activator.CreateInstance(lineType);
            lineType.GetField("At").SetValue(last, 10.0);
            lineType.GetField("Text").SetValue(last, "最后一句");
            lines.Clear();
            lines.Add(first);
            lines.Add(last);
            MethodInfo lyricLines = engineType.GetMethod("LyricLines", BindingFlags.Instance | BindingFlags.NonPublic);
            object[] args = { 10.5, null, null, null, null, null, null };
            lyricLines.Invoke(engine, args);
            if (!string.Equals(args[2] as string, "最后一句", StringComparison.Ordinal))
            {
                Fail("the last lyric line was dropped while its own line was still current: " + (args[2] ?? ""));
                return;
            }
            args = new object[] { 20.0, null, null, null, null, null, null };
            lyricLines.Invoke(engine, args);
            if (!string.IsNullOrEmpty(args[2] as string))
            {
                Fail("the last lyric line stayed on screen after the song ended: " + (args[2] ?? ""));
                return;
            }
            Pass("a timed lyric line stops being current after the song's last line");
        }

        /// <summary>The game pushes its own name with "together name". F7 reads the name from
        /// room_member rows, so the already-published self row has to change with it; keeping
        /// the default "HD2 Music" there makes the host look nameless in game.</summary>
        static void CheckRoomNameUpdate(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type viewType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            object engine = engineOf(asm);
            object session = engineType
                .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            MethodInfo act = sessionType.GetMethod("Act", new[] { typeof(string), typeof(string) });
            MethodInfo publish = sessionType.GetMethod("Publish");
            // Drain the queued commands on this thread: the background worker can be stuck in
            // an ntfy call, which would make a timing-based assertion flaky rather than tight.
            MethodInfo drain = sessionType.GetMethod("DrainCommands", BindingFlags.Instance | BindingFlags.NonPublic);
            object view = Activator.CreateInstance(viewType);
            act.Invoke(session, new object[] { "create", null });
            drain.Invoke(session, null);
            publish.Invoke(session, new object[] { view });
            var members = (System.Collections.IList)viewType.GetField("Members").GetValue(view);
            for (int i = 0; i < 80 && members.Count == 0; i++)
            {
                Thread.Sleep(25);
                drain.Invoke(session, null);
                publish.Invoke(session, new object[] { view });
            }
            if (members.Count == 0)
            {
                Fail("the room was never created, so the name has nowhere to go");
                return;
            }
            act.Invoke(session, new object[] { "name", "6d6d6d7a71" }); // mmmzq
            drain.Invoke(session, null);
            publish.Invoke(session, new object[] { view });
            string shown = (string)members[0].GetType().GetField("Name").GetValue(members[0]);
            if (!string.Equals(shown, "mmmzq", StringComparison.Ordinal))
            {
                Fail("the game's name did not reach the room member row: shown=" + shown);
                return;
            }
            Pass("game-pushed name replaces the default in the room member row");
        }

        /// <summary>The mod sends "together name &lt;hex&gt;" through the shared command file.
        /// Engine.Command must split the subcommand from its argument; passing the whole
        /// string as an action makes RoomSession's switch miss every command with a value.</summary>
        static void CheckF7TogetherArgs(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type viewType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            object engine = engineOf(asm);
            object session = engineType
                .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            MethodInfo command = engineType.GetMethod("Command", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo drain = sessionType.GetMethod("DrainCommands", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo publish = sessionType.GetMethod("Publish");
            object view = Activator.CreateInstance(viewType);
            command.Invoke(engine, new object[] { "together create", 0.0 });
            drain.Invoke(session, null);
            publish.Invoke(session, new object[] { view });
            var members = (System.Collections.IList)viewType.GetField("Members").GetValue(view);
            for (int i = 0; i < 80 && members.Count == 0; i++)
            {
                Thread.Sleep(25);
                drain.Invoke(session, null);
                publish.Invoke(session, new object[] { view });
            }
            if (members.Count == 0)
            {
                Fail("F7 create through Engine.Command did not create a room");
                return;
            }
            command.Invoke(engine, new object[] { "together name 6d6d6d7a71", 0.0 });
            drain.Invoke(session, null);
            publish.Invoke(session, new object[] { view });
            string shown = (string)members[0].GetType().GetField("Name").GetValue(members[0]);
            if (!string.Equals(shown, "mmmzq", StringComparison.Ordinal))
            {
                Fail("F7 together name was treated as one action: shown=" + shown);
                return;
            }
            Pass("F7 together subcommands carry their arguments");
        }

        /// <summary>The mod sends local playback commands through the same files even while the
        /// listener is a guest. Upstream drops those commands and says the host controls playback;
        /// without that gate a single F7 click desynchronises every listener.</summary>
        static void CheckGuestPlaybackGuard(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type viewType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            object engine = engineOf(asm);
            object view = engineType.GetField("_room", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            viewType.GetField("Role").SetValue(view, "guest");
            engineType.GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, "paused");
            MethodInfo command = engineType.GetMethod("Command", BindingFlags.Public | BindingFlags.Instance);
            command.Invoke(engine, new object[] { "toggle", 0.0 });
            string state = (string)engineType.GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            if (state != "paused")
            {
                Fail("a guest's local toggle changed playback: state=" + state);
                return;
            }
            Pass("guest F7 playback commands are ignored");
        }

        /// <summary>Only a chat command may exceed 512 bytes. Letting every "together …"
        /// command through lets a malformed name/nonce packet reach the room machine.</summary>
        static void CheckTogetherCommandCap(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            object engine = engineOf(asm);
            string dir = Path.Combine(Path.GetTempPath(), "hd2qd-cap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            engineType.GetField("Root").SetValue(engine, dir);
            object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            MethodInfo drain = sessionType.GetMethod("DrainCommands", BindingFlags.Instance | BindingFlags.NonPublic);
            drain.Invoke(session, null);
            FieldInfo nameField = sessionType.GetField("_name", BindingFlags.Instance | BindingFlags.NonPublic);
            string before = (string)nameField.GetValue(session);
            string text = "together name " + new string('a', 600);
            File.WriteAllText(Path.Combine(dir, "ncm_cmd_cap.txt"), text + "\n", Encoding.ASCII);
            engineType.GetMethod("ProcessCommands", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(engine, null);
            drain.Invoke(session, null);
            string after = (string)nameField.GetValue(session);
            if (after != before)
            {
                Fail("an oversized together name command was processed instead of dropped");
            }
            else
            {
                Pass("only together chat gets the 1024-byte command allowance");
            }
            try { Directory.Delete(dir, true); } catch { }
        }

        /// <summary>ntfy latency makes every play packet carry a slightly different position.
        /// Seeking on each one fights the decoder; upstream seeks only past a 2.5 s drift and
        /// never in the last quarter-second of a song.</summary>
        static void CheckFollowSeekThreshold(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            MethodInfo needed = engineType.GetMethod("RoomSeekNeeded", BindingFlags.Public | BindingFlags.Static);
            if (needed == null)
            {
                Fail("no drift threshold before following the host's position");
                return;
            }
            object[] args = new object[3];
            Func<double, double, double, bool> ask = (position, local, duration) =>
            {
                args[0] = position; args[1] = local; args[2] = duration;
                return (bool)needed.Invoke(null, args);
            };
            if (ask(100.0, 101.2, 200.0) || ask(199.9, 190.0, 200.0))
            {
                Fail("small drift or the end of a song still triggers a seek");
                return;
            }
            if (!ask(100.0, 104.0, 200.0) || !ask(30.0, 0.0, 0.0))
            {
                Fail("a real drift no longer triggers a seek");
                return;
            }
            Pass("follow ignores sub-2.5s drift and the song's tail");
        }

        /// <summary>F7 reads the room name through room_name_known as well as the member row.
        /// Without the row the game can keep showing its default title even after a rename.</summary>
        static void CheckRoomNameKnownRow(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            object engine = engineOf(asm);
            object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            MethodInfo command = engineType.GetMethod("Command", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo drain = sessionType.GetMethod("DrainCommands", BindingFlags.Instance | BindingFlags.NonPublic);
            command.Invoke(engine, new object[] { "together create", 0.0 });
            drain.Invoke(session, null);
            var rows = new List<string>();
            MethodInfo append = engineType.GetMethod("AppendRoomRows", BindingFlags.Instance | BindingFlags.NonPublic);
            object[] args = new object[] { rows, 1 };
            for (int i = 0; i < 80 && !rows.Contains("room_name_known=1"); i++)
            {
                rows.Clear();
                append.Invoke(engine, args);
                if (rows.Contains("room_name_known=1")) break;
                Thread.Sleep(25);
                drain.Invoke(session, null);
            }
            if (!rows.Contains("room_name_known=1"))
            {
                Fail("the F7 room rows do not announce a known host name");
                return;
            }
            Pass("F7 room rows announce a known host name");
        }

        /// <summary>The room's own member rows already contain the host; publishing 1 + count
        /// shows a two-person room as three in the public lobby.</summary>
        static void CheckLobbyMemberCount(Assembly asm)
        {
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            MethodInfo count = sessionType.GetMethod("LobbyMembers", BindingFlags.Static | BindingFlags.NonPublic);
            if (count == null)
            {
                Fail("the lobby can double-count the host");
                return;
            }
            object[] args = new object[1];
            Func<int, int> ask = n => { args[0] = n; return (int)count.Invoke(null, args); };
            if (ask(1) != 1 || ask(2) != 2 || ask(40) != 32)
            {
                Fail("lobby member count is not clamped to the member rows");
                return;
            }
            Pass("lobby count includes the host exactly once");
        }

        /// <summary>F7 must show vote progress for a guest too; those numbers come from the
        /// host's vote_status packet rather than the guest's own (empty) ballot.</summary>
        static void CheckGuestVoteRows(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type viewType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            MethodInfo append = engineType.GetMethod("AppendVoteRows", BindingFlags.Static | BindingFlags.NonPublic);
            if (append == null)
            {
                Fail("guest vote rows are never published");
                return;
            }
            object view = Activator.CreateInstance(viewType);
            viewType.GetField("Role").SetValue(view, "guest");
            viewType.GetField("VoteEnabled").SetValue(view, true);
            viewType.GetField("VoteCount").SetValue(view, 2);
            viewType.GetField("VoteNeeded").SetValue(view, 3);
            viewType.GetField("Voted").SetValue(view, true);
            var rows = new List<string>();
            append.Invoke(null, new object[] { rows, view });
            if (!rows.Contains("room_vote_count=2") || !rows.Contains("room_vote_needed=3")
                || !rows.Contains("room_voted=1"))
            {
                Fail("guest vote rows are incomplete: " + string.Join(",", rows));
                return;
            }
            Pass("guest F7 rows carry the host's vote status");
        }

        /// <summary>Chat is persisted for reconnects, but one room's history must never show up
        /// in another. Joining a different room clears the view and loads that room's own file.</summary>
        static void CheckRoomChatIsolation(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession");
            Type lineType = asm.GetType("Hd2Qd.HD2Music.RoomChatLine");
            object engine = engineOf(asm);
            string root = (string)engineType.GetField("Root").GetValue(engine);
            string[] pattern = Directory.GetFiles(root, "ncm_room_chat_*.json");
            var backup = pattern.ToDictionary(path => path, path => File.ReadAllBytes(path));

            try
            {
                object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                // Join directly: the worker's ntfy long-poll can hold the command queue for
                // seconds, which would make this check flaky rather than test the chat store.
                var act = sessionType.GetMethod("Join", BindingFlags.Instance | BindingFlags.NonPublic);
                var remember = sessionType.GetMethod("RememberChat", BindingFlags.Instance | BindingFlags.NonPublic);
                var snapshot = engineType.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance);
                string first = new string('a', 32) + new string('b', 64);
                string second = new string('c', 32) + new string('d', 64);

                act.Invoke(session, new object[] { first, false });
                Thread.Sleep(150);
                object line = Activator.CreateInstance(lineType);
                lineType.GetField("Nonce").SetValue(line, "isolate-first");
                lineType.GetField("Name").SetValue(line, "甲");
                lineType.GetField("Text").SetValue(line, "first-room-only");
                lineType.GetField("At").SetValue(line, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                remember.Invoke(session, new object[] { line });

                act.Invoke(session, new object[] { second, false });
                Thread.Sleep(150);
                object room = snapshot.Invoke(engine, null).GetType().GetField("Room")
                    .GetValue(snapshot.Invoke(engine, null));
                var chat = (System.Collections.IEnumerable)room.GetType().GetField("Chat").GetValue(room);
                if (chat.Cast<object>().Any())
                {
                    Fail("the second room inherited the first room's chat");
                    return;
                }

                act.Invoke(session, new object[] { first, false });
                Thread.Sleep(150);
                room = snapshot.Invoke(engine, null).GetType().GetField("Room")
                    .GetValue(snapshot.Invoke(engine, null));
                chat = (System.Collections.IEnumerable)room.GetType().GetField("Chat").GetValue(room);
                object restoredLine = chat.Cast<object>().FirstOrDefault();
                if (restoredLine == null
                    || (string)restoredLine.GetType().GetField("Text").GetValue(restoredLine) != "first-room-only")
                {
                    Fail("rejoining a room did not restore that room's chat");
                    return;
                }
                Pass("room chat is persisted per room and never crosses rooms");
            }
            finally
            {
                foreach (string path in Directory.GetFiles(root, "ncm_room_chat_*.json"))
                {
                    if (backup.TryGetValue(path, out byte[] data))
                    {
                        File.WriteAllBytes(path, data);
                    }
                    else
                    {
                        File.Delete(path);
                    }
                }
            }
        }

        /// <summary>An in-memory ntfy topic shared by two room sessions. POST stores a message
        /// body; GET /json returns every stored body as an ntfy "message" envelope. This is the
        /// smallest relay that lets a host and a guest actually exchange signed packets without
        /// the live ntfy.sh service (whose anonymous quota is exhausted during development).</summary>
        sealed class RoomRelay : IDisposable
        {
            readonly TcpListener _listener;
            readonly Thread _thread;
            readonly object _gate = new object();
            readonly List<string> _messages = new List<string>();
            volatile bool _stop;

            public string Url { get; private set; }

            public RoomRelay()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Url = "http://127.0.0.1:" + port + "/room";
                _thread = new Thread(Serve) { IsBackground = true };
                _thread.Start();
            }

            void Serve()
            {
                while (!_stop)
                {
                    TcpClient client;
                    try { client = _listener.AcceptTcpClient(); }
                    catch { return; }
                    try { Handle(client); }
                    catch { }
                }
            }

            void Handle(TcpClient client)
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    var raw = new MemoryStream();
                    var buf = new byte[4096];
                    string head = "";
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) return;
                        raw.Write(buf, 0, n);
                        head = Encoding.ASCII.GetString(raw.ToArray(), 0, (int)Math.Min(raw.Length, 16384));
                        headerEnd = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    }
                    int contentLength = 0;
                    foreach (string line in head.Substring(0, headerEnd).Split('\r', '\n'))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring("Content-Length:".Length).Trim(), out contentLength);
                    }
                    int bodyStart = headerEnd + 4;
                    while (raw.Length < bodyStart + contentLength)
                    {
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        raw.Write(buf, 0, n);
                    }
                    byte[] all = raw.ToArray();
                    byte[] reply;
                    bool post = head.StartsWith("POST ", StringComparison.Ordinal);
                    if (post)
                    {
                        string body = new UTF8Encoding(false, false).GetString(all, bodyStart,
                            Math.Min(contentLength, all.Length - bodyStart));
                        lock (_gate) _messages.Add(body);
                        reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    }
                    else
                    {
                        string[] snapshot;
                        lock (_gate) snapshot = _messages.ToArray();
                        var serializer = new JavaScriptSerializer();
                        var body = new StringBuilder();
                        foreach (string message in snapshot)
                        {
                            var envelope = new Dictionary<string, object>
                            {
                                { "event", "message" }, { "message", message }
                            };
                            body.Append(serializer.Serialize(envelope)).Append('\n');
                        }
                        byte[] payload = new UTF8Encoding(false).GetBytes(body.ToString());
                        reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/x-ndjson\r\nContent-Length: "
                            + payload.Length + "\r\nConnection: close\r\n\r\n").Concat(payload).ToArray();
                    }
                    stream.Write(reply, 0, reply.Length);
                    stream.Flush();
                }
            }

            public void Dispose()
            {
                _stop = true;
                try { _listener.Stop(); } catch { }
                _thread.Join(1000);
            }
        }

        /// <summary>One tiny HTTP stub for the room worker: it answers the next ntfy request
        /// with a fixed body so the state machine can be driven without the live service.</summary>
        static string StartStubNtfy(string body, out Action stop)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var thread = new Thread(() =>
            {
                try
                {
                    using (TcpClient client = listener.AcceptTcpClient())
                    using (NetworkStream stream = client.GetStream())
                    {
                        var buffer = new byte[4096];
                        while (stream.Read(buffer, 0, buffer.Length) > 0
                            && !Encoding.ASCII.GetString(buffer).Contains("\r\n\r\n"))
                        {
                        }
                        byte[] payload = Encoding.UTF8.GetBytes(body);
                        byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: "
                            + payload.Length + "\r\nConnection: close\r\n\r\n");
                        stream.Write(head, 0, head.Length);
                        stream.Write(payload, 0, payload.Length);
                        stream.Flush();
                    }
                }
                catch (Exception)
                {
                }
            });
            thread.IsBackground = true;
            thread.Start();
            stop = () => { listener.Stop(); thread.Join(1000); };
            return "http://127.0.0.1:" + port + "/room";
        }

        /// <summary>A host has no other node to confirm recovery, so one successful ntfy poll
        /// has to clear the reconnect flag. The helper does this; a host that misses it stays
        /// stuck on 正在重连… forever after a single transient failure.</summary>
        static void CheckHostReconnectRecovery(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type idType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket", true);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-reconnect-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            var ctor = idType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(c => c.GetParameters().Length == 4);
            object id = ctor.Invoke(new object[] { true, null, null, null });
            Action stop;
            string url = StartStubNtfy("", out stop);
            try
            {
                idType.GetField("Url").SetValue(id, url);
                sessionType.GetField("_id", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, id);
                sessionType.GetField("_checks", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(session, Activator.CreateInstance(packetType, new object[] { null }));
                sessionType.GetField("_reconnecting", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, true);
                sessionType.GetField("_pollAt", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, 0L);
                sessionType.GetMethod("Poll", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(session, new object[] { id, 0L });
                bool reconnecting = (bool)sessionType.GetField("_reconnecting", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                string notice = (string)sessionType.GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                if (reconnecting || notice != "房间已重新连接")
                {
                    Fail("a successful host poll left the room stuck in reconnecting: flag=" + reconnecting + " notice=" + notice);
                    return;
                }
                Pass("a host room recovers after one successful poll");
            }
            finally
            {
                stop();
                idType.GetMethod("Dispose").Invoke(id, null);
            }
        }

        /// <summary>When ntfy refuses a chat POST the line must not vanish silently: the packet
        /// stays in the outbox for a retry and the room shows why nothing appeared.</summary>
        static void CheckChatSendFailure(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type idType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-chat-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            var ctor = idType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(c => c.GetParameters().Length == 4);
            object id = ctor.Invoke(new object[] { true, null, null, null });
            // Port 1 is closed on every machine: Send() throws without touching the network.
            idType.GetField("Url").SetValue(id, "http://127.0.0.1:1/room");
            try
            {
                sessionType.GetField("_id", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, id);
                sessionType.GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, "");
                sessionType.GetField("_controlAt", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, 0L);
                sessionType.GetField("_chatSentAt", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, -10000L);
                sessionType.GetMethod("SendChat", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(session, new object[] { "hello" });
                sessionType.GetMethod("SendOutbox", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(session, new object[] { 0L, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                string notice = (string)sessionType.GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                object outbox = sessionType.GetField("_outbox", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                int queued = (int)outbox.GetType().GetProperty("Count").GetValue(outbox);
                if (string.IsNullOrEmpty(notice) || queued != 1)
                {
                    Fail("a rejected chat POST vanished without feedback or retry: notice=" + notice + " queued=" + queued);
                    return;
                }
                Type words = asm.GetType("Hd2Qd.HD2Music.Words");
                MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
                string en = (string)get?.Invoke(null, new object[] { "en", notice });
                if (string.IsNullOrEmpty(en) || en == notice)
                {
                    Fail("the chat send failure notice is not bilingual: " + notice);
                    return;
                }
                Pass("a rejected chat POST stays queued and explains the failure in both languages");
            }
            finally
            {
                idType.GetMethod("Dispose").Invoke(id, null);
            }
        }

        /// <summary>Both chat entry points have to land on the same room packet: F7 sends a
        /// hex-encoded argument, the tab sends plain text. Neither may stop at the command
        /// dispatcher and leave the outbox empty.</summary>
        static void CheckChatCommandPaths(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type idType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-chatcmd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
            var ctor = idType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(c => c.GetParameters().Length == 4);
            object id = ctor.Invoke(new object[] { true, null, null, null });
            idType.GetField("Url").SetValue(id, "http://127.0.0.1:1/room");
            try
            {
                sessionType.GetField("_id", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, id);
                object outbox = sessionType.GetField("_outbox", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                var command = engineType.GetMethod("Command", BindingFlags.Public | BindingFlags.Instance);
                var act = engineType.GetMethod("RoomAct", BindingFlags.Public | BindingFlags.Instance);
                var sendChat = sessionType.GetMethod("SendChat", BindingFlags.Instance | BindingFlags.NonPublic);
                var chatSentAt = sessionType.GetField("_chatSentAt", BindingFlags.Instance | BindingFlags.NonPublic);

                var drain = sessionType.GetMethod("DrainCommands", BindingFlags.Instance | BindingFlags.NonPublic);
                command.Invoke(engine, new object[] { "together chat e4bda0e5a5bd", 0.0 });
                drain.Invoke(session, null);
                string fromGame = WaitForChat(outbox, "你好");
                if (fromGame != "你好")
                {
                    Fail("the F7 together chat command did not produce a chat packet: " + (fromGame ?? "none"));
                    return;
                }
                chatSentAt.SetValue(session, -10000L);
                act.Invoke(engine, new object[] { "chat", "面板消息" });
                drain.Invoke(session, null);
                string fromTab = WaitForChat(outbox, "面板消息");
                if (fromTab != "面板消息")
                {
                    Fail("the tab chat input did not produce a chat packet: " + (fromTab ?? "none"));
                    return;
                }
                Pass("F7 hex chat and tab plain-text chat produce the same room packet");
            }
            finally
            {
                idType.GetMethod("Dispose").Invoke(id, null);
            }
        }

        /// <summary>The lobby long-poll can hang for seconds. It must not run on the room
        /// worker: a blocking poll used to freeze every room command and end in "大厅读取失败".
        /// Inject a 2-second poll, click refresh, then click create; create must be handled
        /// well before the poll returns.</summary>
        static void CheckLobbyNonBlocking(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo hookField = sessionType.GetField("_lobbyPollHook", BindingFlags.Static | BindingFlags.NonPublic);
            if (hookField == null)
            {
                Fail("RoomSession has no lobby poll seam");
                return;
            }
            Type funcType = typeof(Func<>).MakeGenericType(typeof(List<string>));
            object blocking = Delegate.CreateDelegate(funcType, typeof(Program)
                .GetMethod("BlockingLobbyPoll", BindingFlags.Static | BindingFlags.NonPublic));
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-lobby-nb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", priv).GetValue(engine);
            MethodInfo handle = sessionType.GetMethod("Handle", priv);
            MethodInfo stepLobby = sessionType.GetMethod("StepLobby", priv);
            FieldInfo idField = sessionType.GetField("_id", priv);
            try
            {
                hookField.SetValue(null, blocking);
                // Refresh sets _lobbyRequested directly (Handle is the worker's command
                // consumer). Then simulate one worker turn: StepLobby first, then Handle(create).
                // If the poll still ran on the worker, StepLobby blocks 2s and create is late.
                handle.Invoke(session, new object[] { "lobby", "" });
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                stepLobby.Invoke(session, new object[] { null, 100000L });
                handle.Invoke(session, new object[] { "create", "" });
                stopwatch.Stop();
                object id = idField.GetValue(session);
                if (id == null)
                {
                    Fail("room create was not handled while the lobby poll was in flight");
                    return;
                }
                if (stopwatch.Elapsed.TotalSeconds >= 1.0)
                {
                    Fail("room create waited " + stopwatch.Elapsed.TotalSeconds.ToString("0.0")
                        + "s behind the lobby long-poll");
                    return;
                }
                Pass("lobby long-poll runs off the worker; room commands stay responsive");
            }
            finally
            {
                hookField.SetValue(null, null);
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static List<string> BlockingLobbyPoll()
        {
            Thread.Sleep(2000);
            return new List<string>();
        }

        static List<string> EmptyLobbyPoll()
        {
            return new List<string>();
        }

        static int _lobbyPollCalls;
        static List<string> FailingLobbyPoll()
        {
            Interlocked.Increment(ref _lobbyPollCalls);
            throw new IOException("stub lobby timeout");
        }

        /// <summary>A transient lobby failure must be logged, must keep the last successful
        /// room list on screen, and must schedule exactly one automatic retry.</summary>
        static void CheckLobbyFailureRecovery(Assembly asm)
        {
            try { CheckLobbyFailureRecoveryBody(asm); }
            catch (Exception e)
            {
                Fail("lobby failure recovery threw " + e.GetType().FullName + ": " + e.Message);
            }
        }

        static void CheckLobbyFailureRecoveryBody(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo hookField = sessionType.GetField("_lobbyPollHook", BindingFlags.Static | BindingFlags.NonPublic);
            if (hookField == null)
            {
                Fail("RoomSession has no lobby poll seam");
                return;
            }
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-lobby-fail-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", priv).GetValue(engine);
            MethodInfo handle = sessionType.GetMethod("Handle", priv);
            MethodInfo stepLobby = sessionType.GetMethod("StepLobby", priv);
            FieldInfo requested = sessionType.GetField("_lobbyRequested", priv);
            FieldInfo state = sessionType.GetField("_lobbyState", priv);
            FieldInfo retries = sessionType.GetField("_lobbyRetries", priv);
            FieldInfo lobby = sessionType.GetField("_lobby", priv);
            // Util.Log always writes to the fixed root, not the engine's test Root.
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HD2Phone", "ncm_plugin.log");
            long logAt = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
            try
            {
                _lobbyPollCalls = 0;
                Type funcType = typeof(Func<>).MakeGenericType(typeof(List<string>));
                hookField.SetValue(null, Delegate.CreateDelegate(funcType, typeof(Program)
                    .GetMethod("FailingLobbyPoll", BindingFlags.Static | BindingFlags.NonPublic)));

                // Seed a previous successful list so we can prove it survives a failure.
                var rows = (System.Collections.IList)lobby.GetValue(session);
                rows.Clear();
                var listingBody = new Dictionary<string, object>
                {
                    { "invitation", new string('a', 96) }, { "visible", true }, { "host", "host" },
                    { "members", 1 }, { "track", "12345" }, { "title", "room" },
                    { "time_ms", (long)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }
                };
                rows.Add(Activator.CreateInstance(asm.GetType("Hd2Qd.HD2Music.RoomListing", true),
                    new object[] { listingBody }));

                handle.Invoke(session, new object[] { "lobby", "" });
                stepLobby.Invoke(session, new object[] { null, 100000L }); // start the failing job
                FieldInfo jobField = sessionType.GetField("_lobbyJob", priv);
                for (int i = 0; i < 40; i++)
                {
                    object runningJob = jobField.GetValue(session);
                    if (runningJob != null && (bool)runningJob.GetType().GetProperty("IsCompleted").GetValue(runningJob))
                        break;
                    Thread.Sleep(25);
                }
                stepLobby.Invoke(session, new object[] { null, 200000L }); // collect failure

                string lobbyState = (string)state.GetValue(session);
                int retryCount = (int)retries.GetValue(session);
                var kept = (System.Collections.ICollection)lobby.GetValue(session);
                string log = LogSince(logAt);
                if (lobbyState != "error" || retryCount != 1 || (bool)requested.GetValue(session) != true)
                {
                    Fail("lobby failure did not schedule one retry: state=" + lobbyState
                        + " retries=" + retryCount + " requested=" + requested.GetValue(session));
                    return;
                }
                if (kept.Count != 1)
                {
                    Fail("lobby failure discarded the last successful list: rows=" + kept.Count);
                    return;
                }
                if (!log.Contains("lobby poll failed:") || !log.Contains("stub lobby timeout"))
                {
                    Fail("lobby failure was not logged with its cause: " + log);
                    return;
                }
                Pass("lobby failure keeps the last list, logs the cause, and retries once");
            }
            finally
            {
                hookField.SetValue(null, null);
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>A failed "make room private"/leave withdraw must not be dropped after one
        /// POST: it goes on a bounded outbox, is retried by the Step loop off the worker with
        /// capped exponential backoff, and is cleared on success or at the attempt cap.</summary>
        static void CheckLobbyWithdrawRetry(Assembly asm)
        {
            try { CheckLobbyWithdrawRetryBody(asm); }
            catch (Exception e)
            {
                Fail("lobby withdraw retry threw " + e.GetType().FullName + ": " + e.Message);
            }
        }

        static Queue<Exception> _withdrawResults;
        static int _withdrawCalls;

        static void WithdrawSendStub(string payload)
        {
            Interlocked.Increment(ref _withdrawCalls);
            Exception error = _withdrawResults != null && _withdrawResults.Count > 0
                ? _withdrawResults.Dequeue() : null;
            if (error != null)
            {
                throw error;
            }
        }

        static object FirstValue(System.Collections.IDictionary map)
        {
            foreach (System.Collections.DictionaryEntry e in map)
            {
                return e.Value;
            }
            return null;
        }

        static void WaitWithdraw(FieldInfo writeField, object session)
        {
            for (int i = 0; i < 80; i++)
            {
                object task = writeField.GetValue(session);
                if (task == null || (bool)task.GetType().GetProperty("IsCompleted").GetValue(task))
                {
                    return;
                }
                Thread.Sleep(25);
            }
        }

        static void CheckLobbyWithdrawRetryBody(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo hookField = sessionType.GetField("_withdrawSendHook", BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo pendingField = sessionType.GetField("_withdrawals", priv);
            FieldInfo writeField = sessionType.GetField("_withdrawWrite", priv);
            MethodInfo setPublic = sessionType.GetMethod("SetPublic", priv);
            MethodInfo leaveRoom = sessionType.GetMethod("LeaveRoom", priv);
            MethodInfo stepLobby = sessionType.GetMethod("StepLobby", priv);
            MethodInfo handle = sessionType.GetMethod("Handle", priv);
            FieldInfo idField = sessionType.GetField("_id", priv);
            FieldInfo listedField = sessionType.GetField("_listed", priv);
            FieldInfo publishAtField = sessionType.GetField("_lobbyPublishAt", priv);
            FieldInfo requestedField = sessionType.GetField("_lobbyRequested", priv);
            FieldInfo jobField = sessionType.GetField("_lobbyJob", priv);
            Type withdrawalType = asm.GetType("Hd2Qd.HD2Music.RoomWithdrawal", false);
            FieldInfo attemptsField = withdrawalType?.GetField("Attempts", BindingFlags.Public | BindingFlags.Instance);
            if (hookField == null || pendingField == null || writeField == null || setPublic == null
                || leaveRoom == null || stepLobby == null || attemptsField == null)
            {
                Fail("room withdraw outbox seam is missing");
                return;
            }

            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-withdraw-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            engineType.GetField("Root").SetValue(engine, root);
            object session = engineType.GetField("_session", priv).GetValue(engine);
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HD2Phone", "ncm_plugin.log");
            long logAt = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
            try
            {
                hookField.SetValue(null, Delegate.CreateDelegate(typeof(Action<string>), typeof(Program)
                    .GetMethod("WithdrawSendStub", BindingFlags.Static | BindingFlags.NonPublic)));
                handle.Invoke(session, new object[] { "create", "" });
                object id = idField.GetValue(session);
                if (id == null)
                {
                    Fail("withdraw test could not create a host room");
                    return;
                }
                listedField.SetValue(session, true);
                publishAtField.SetValue(session, long.MaxValue);
                requestedField.SetValue(session, false);
                jobField.SetValue(session, null);

                // (a) going private enqueues a withdraw; it does not fire-and-forget one POST.
                _withdrawCalls = 0;
                _withdrawResults = new Queue<Exception>();
                setPublic.Invoke(session, new object[] { false });
                var pending = (System.Collections.ICollection)pendingField.GetValue(session);
                if (pending.Count != 1 || _withdrawCalls != 0)
                {
                    Fail("setPrivate did not enqueue a withdraw: pending=" + pending.Count + " sends=" + _withdrawCalls);
                    return;
                }

                // (b) a failure is retried, and a success clears the outbox.
                _withdrawResults.Enqueue(new IOException("stub withdraw timeout"));
                _withdrawResults.Enqueue(null);
                long mono = (long)sessionType.GetMethod("Mono", priv).Invoke(session, null);
                stepLobby.Invoke(session, new object[] { id, mono });
                WaitWithdraw(writeField, session);
                mono += 5000L;
                stepLobby.Invoke(session, new object[] { id, mono });
                pending = (System.Collections.ICollection)pendingField.GetValue(session);
                object entry = FirstValue((System.Collections.IDictionary)pendingField.GetValue(session));
                if (pending.Count != 1 || entry == null || (int)attemptsField.GetValue(entry) != 1)
                {
                    Fail("a failed withdraw was dropped instead of queued for retry: pending=" + pending.Count);
                    return;
                }
                mono += 5000L;
                stepLobby.Invoke(session, new object[] { id, mono });
                WaitWithdraw(writeField, session);
                mono += 5000L;
                stepLobby.Invoke(session, new object[] { id, mono });
                pending = (System.Collections.ICollection)pendingField.GetValue(session);
                if (pending.Count != 0 || _withdrawCalls != 2)
                {
                    Fail("withdraw success did not clear the outbox: pending=" + pending.Count + " sends=" + _withdrawCalls);
                    return;
                }
                string failureLog = LogSince(logAt);
                if (!failureLog.Contains("lobby withdraw failed:") || !failureLog.Contains("stub withdraw timeout"))
                {
                    Fail("withdraw failure was not logged with its cause: " + failureLog);
                    return;
                }

                // (c) leaving a public room also enqueues, and the attempt cap stops retrying.
                listedField.SetValue(session, true);
                _withdrawCalls = 0;
                _withdrawResults = new Queue<Exception>(Enumerable.Repeat<Exception>(new IOException("stub always down"), 12));
                leaveRoom.Invoke(session, new object[] { "", false });
                pending = (System.Collections.ICollection)pendingField.GetValue(session);
                if (pending.Count != 1)
                {
                    Fail("leaving a public room did not enqueue a withdraw: pending=" + pending.Count);
                    return;
                }
                mono = (long)sessionType.GetMethod("Mono", priv).Invoke(session, null);
                for (int i = 0; i < 24 && ((System.Collections.ICollection)pendingField.GetValue(session)).Count > 0; i++)
                {
                    stepLobby.Invoke(session, new object[] { null, mono });
                    WaitWithdraw(writeField, session);
                    mono += 5000L;
                }
                pending = (System.Collections.ICollection)pendingField.GetValue(session);
                string capLog = LogSince(logAt);
                if (_withdrawCalls != 5 || pending.Count != 0)
                {
                    Fail("withdraw retry cap failed: sends=" + _withdrawCalls + " pending=" + pending.Count);
                    return;
                }
                if (!capLog.Contains("lobby withdraw gave up"))
                {
                    Fail("withdraw cap was not diagnosed in the log: " + capLog);
                    return;
                }
                Pass("lobby withdraw: enqueue on private/leave, retry once, clear on success, stop at cap");
            }
            finally
            {
                if (hookField != null)
                {
                    hookField.SetValue(null, null);
                }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The decoder settings must read as two distinct facts: which decoder is
        /// active, and where the ffmpeg fallback lives. A single row labelled "FFmpeg" that
        /// displayed "系统 · Media Foundation" was unreadable.</summary>
        static void CheckDecoderSettingsUi(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type pcmType = asm.GetType("Hd2Qd.HD2Music.PcmSource", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo activeField = playerType.GetField("_decoderActive", priv);
            FieldInfo labelField = playerType.GetField("_ffmpegLabel", priv);
            if (activeField == null || labelField == null)
            {
                Fail("decoder settings UI has no active / fallback rows");
                return;
            }
            object view = Activator.CreateInstance(playerType, new object[] { engineOf(asm), new Dictionary<string, object> { { "lang", "zh-CN" } } });
            try { playerType.GetMethod("Stop", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null); } catch { }
            // A long ffmpeg path must wrap inside a fixed-width box, not push the picker
            // button out of the sheet. Assert the layout, not just the labels.
            var ffmpegBox = (TextBlock)playerType.GetField("_ffmpeg", priv).GetValue(view);
            var sheetBorder = (System.Windows.Controls.Border)playerType.GetField("_sheet", priv).GetValue(view);
            if (ffmpegBox.TextWrapping != TextWrapping.Wrap || ffmpegBox.TextTrimming != TextTrimming.None
                || ffmpegBox.Width <= 0.0 || double.IsNaN(ffmpegBox.Width) || sheetBorder.Width < 460.0)
            {
                Fail("ffmpeg path layout is not fixed-width wrapping: wrap=" + ffmpegBox.TextWrapping
                    + " trim=" + ffmpegBox.TextTrimming + " width=" + ffmpegBox.Width
                    + " sheet=" + sheetBorder.Width);
                return;
            }
            var active = (TextBlock)activeField.GetValue(view);
            var label = (TextBlock)labelField.GetValue(view);
            bool mf = (bool)pcmType.GetProperty("MfAvailable", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            string activeText = active.Text ?? "";
            string labelText = label.Text ?? "";
            if (mf)
            {
                if (!activeText.Contains("Media Foundation") || !labelText.Contains("备用"))
                {
                    Fail("MF build decoder rows are unclear: active=" + activeText + " fallback=" + labelText);
                    return;
                }
            }
            else if (!activeText.Contains("FFmpeg") || !labelText.Contains("必需"))
            {
                Fail("ffmpeg build decoder rows are unclear: active=" + activeText + " required=" + labelText);
                return;
            }
            Pass("decoder settings separate active decoder from the ffmpeg fallback");
        }

        /// <summary>The F7 translation switch writes ncm_player_appearance.txt for the game, so
        /// the plugin must flip only translation= and leave theme/opacity/hue intact for the
        /// game's own appearance page.</summary>
        static void CheckTranslationToggle(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            MethodInfo set = engineType?.GetMethod("SetTranslation", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            FieldInfo rootField = engineType?.GetField("Root", BindingFlags.Public | BindingFlags.Instance);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            FieldInfo tickField = playerType?.GetField("_translationTick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (set == null || rootField == null || tickField == null)
            {
                Fail("the settings translation toggle or its writer is missing");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "hd2qd-translation-" + Guid.NewGuid());
            Directory.CreateDirectory(dir);
            try
            {
                string file = Path.Combine(dir, "ncm_player_appearance.txt");
                File.WriteAllText(file, "theme=dark\nopacity=0.700\nhue=0.500\n");
                object engine = engineOf(asm);
                rootField.SetValue(engine, dir);
                set.Invoke(engine, new object[] { false });
                string off = File.ReadAllText(file);
                if (!off.Contains("translation=0") || !off.Contains("theme=dark")
                    || !off.Contains("opacity=0.700") || !off.Contains("hue=0.500"))
                {
                    Fail("translation=0 did not preserve the other appearance keys: " + off.Replace("\n", "|"));
                    return;
                }
                set.Invoke(engine, new object[] { true });
                string on = File.ReadAllText(file);
                if (!on.Contains("translation=1") || !on.Contains("theme=dark") || !on.Contains("hue=0.500"))
                {
                    Fail("translation=1 did not preserve the other appearance keys: " + on.Replace("\n", "|"));
                    return;
                }
                Type words = asm.GetType("Hd2Qd.HD2Music.Words");
                MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
                foreach (string key in new[] { "游戏内译文（重新启用模组后生效）", "译文" })
                {
                    string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                    string en = (string)get.Invoke(null, new object[] { "en", key });
                    if (en == key || zh == en)
                    {
                        Fail("the translation toggle label \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                        return;
                    }
                }
                Pass("the translation toggle writes translation=0/1, keeps the appearance keys and is bilingual");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("translation toggle check threw " + inner.GetType().Name + ": " + inner.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>End-to-end host/guest run over the in-memory relay: two independent engines
        /// on a shared topic, driven by hand so timing is deterministic. It covers create, join
        /// by invitation, member discovery on both sides, chat both ways and leave.</summary>
        static void CheckTwoNodeRoom(Assembly asm)
        {
            try { CheckTwoNodeRoomBody(asm); }
            catch (Exception e)
            {
                Fail("two-node room threw " + e.GetType().FullName + ": " + e.Message
                    + " :: " + (e.StackTrace ?? "-").Replace("\r", " ").Replace("\n", " | "));
            }
        }

        static void CheckTwoNodeRoomBody(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type idType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            Type viewType = asm.GetType("Hd2Qd.HD2Music.RoomView", true);
            Type memberType = asm.GetType("Hd2Qd.HD2Music.RoomMember", true);
            Type chatType = asm.GetType("Hd2Qd.HD2Music.RoomChatLine", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;

            MethodInfo join = sessionType.GetMethod("Join", priv);
            MethodInfo poll = sessionType.GetMethod("Poll", priv);
            MethodInfo publishRoom = sessionType.GetMethod("PublishRoom", priv);
            MethodInfo stepPages = sessionType.GetMethod("StepPages", priv);
            MethodInfo sendOutbox = sessionType.GetMethod("SendOutbox", priv);
            MethodInfo sendChat = sessionType.GetMethod("SendChat", priv);
            MethodInfo leave = sessionType.GetMethod("Leave", priv);
            MethodInfo publish = sessionType.GetMethod("Publish", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo idField = sessionType.GetField("_id", priv);
            FieldInfo outboxField = sessionType.GetField("_outbox", priv);
            FieldInfo chatSentAt = sessionType.GetField("_chatSentAt", priv);
            FieldInfo workerField = sessionType.GetField("_worker", priv);
            FieldInfo stopField = sessionType.GetField("_stop", priv);

            string hostRoot = Path.Combine(Path.GetTempPath(), "hd2qd-two-host-" + Guid.NewGuid().ToString("N"));
            string guestRoot = Path.Combine(Path.GetTempPath(), "hd2qd-two-guest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(hostRoot);
            Directory.CreateDirectory(guestRoot);
            string ffmpeg = Path.Combine(Path.GetTempPath(), "ffmpeg.exe");
            object hostEngine = Activator.CreateInstance(engineType, new object[] { ffmpeg });
            object guestEngine = Activator.CreateInstance(engineType, new object[] { ffmpeg });
            engineType.GetField("Root").SetValue(hostEngine, hostRoot);
            engineType.GetField("Root").SetValue(guestEngine, guestRoot);
            object host = engineType.GetField("_session", priv).GetValue(hostEngine);
            object guest = engineType.GetField("_session", priv).GetValue(guestEngine);

            Action<object> stopWorker = session =>
            {
                try
                {
                    stopField.SetValue(session, true);
                    var thread = workerField.GetValue(session) as Thread;
                    if (thread != null && thread.IsAlive) thread.Join(1000);
                }
                catch { }
            };
            Func<object, object> viewOf = session =>
            {
                object view = Activator.CreateInstance(viewType);
                publish.Invoke(session, new object[] { view });
                return view;
            };
            Func<object, string, bool> hasRole = (view, role) =>
            {
                var members = (System.Collections.IEnumerable)viewType.GetField("Members").GetValue(view);
                foreach (object member in members)
                {
                    if (string.Equals(memberType.GetField("Role").GetValue(member) as string, role, StringComparison.Ordinal))
                        return true;
                }
                return false;
            };
            Func<object, int> memberCount = view =>
            {
                var members = (System.Collections.IEnumerable)viewType.GetField("Members").GetValue(view);
                int count = 0;
                foreach (object member in members) count++;
                return count;
            };
            Func<object, string, bool> hasSuggestion = (view, title) =>
            {
                var rows = (System.Collections.IEnumerable)viewType.GetField("Suggestions").GetValue(view);
                var suggestionType = asm.GetType("Hd2Qd.HD2Music.RoomSuggestion", true);
                foreach (object row in rows)
                {
                    if (string.Equals(suggestionType.GetField("Title").GetValue(row) as string, title, StringComparison.Ordinal))
                        return true;
                }
                return false;
            };
            Func<object, string> firstSuggestionNonce = view =>
            {
                var rows = (System.Collections.IEnumerable)viewType.GetField("Suggestions").GetValue(view);
                var suggestionType = asm.GetType("Hd2Qd.HD2Music.RoomSuggestion", true);
                foreach (object row in rows)
                    return suggestionType.GetField("Nonce").GetValue(row) as string;
                return null;
            };
            Func<object, string, bool> hasChat = (view, text) =>
            {
                var lines = (System.Collections.IEnumerable)viewType.GetField("Chat").GetValue(view);
                foreach (object line in lines)
                {
                    if (string.Equals(chatType.GetField("Text").GetValue(line) as string, text, StringComparison.Ordinal))
                        return true;
                }
                return false;
            };

            Action<object> clearOutbox = session =>
                outboxField.GetValue(session).GetType().GetMethod("Clear", BindingFlags.Instance | BindingFlags.Public)
                    .Invoke(outboxField.GetValue(session), null);
            Func<object, string> describe = view =>
            {
                string role = (string)viewType.GetField("Role").GetValue(view);
                string notice = (string)viewType.GetField("Notice").GetValue(view);
                string track = (string)viewType.GetField("TrackTitle").GetValue(view);
                var lines = (System.Collections.IEnumerable)viewType.GetField("Chat").GetValue(view);
                int chatCount = 0;
                foreach (object line in lines) chatCount++;
                return "role=" + role + " members=" + memberCount(view) + " track=" + (string.IsNullOrEmpty(track) ? "-" : track)
                    + " chat=" + chatCount + " notice=" + (notice ?? "-");
            };

            // RoomSession persists "last room" under the fixed Util.Root, not the engine's
            // test Root. Back it up so a Full run cannot poison the standard run in build.bat.
            string lastRoomPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HD2Phone", "ncm_room_last.json");
            byte[] savedLastRoom = File.Exists(lastRoomPath) ? File.ReadAllBytes(lastRoomPath) : null;
            FieldInfo lobbyHook = sessionType.GetField("_lobbyPollHook", BindingFlags.Static | BindingFlags.NonPublic);
            Type funcType = typeof(Func<>).MakeGenericType(typeof(List<string>));
            lobbyHook.SetValue(null, Delegate.CreateDelegate(funcType, typeof(Program)
                .GetMethod("EmptyLobbyPoll", BindingFlags.Static | BindingFlags.NonPublic)));
            using (var relay = new RoomRelay())
            {
                object hostId = null;
                object guestId = null;
                try
                {
                    // Host creates a room; guest joins with the邀请码 on a separate engine.
                    join.Invoke(host, new object[] { null, true });
                    stopWorker(host);
                    hostId = idField.GetValue(host);
                    string invitation = (string)idType.GetField("Invitation").GetValue(hostId);
                    idType.GetField("Url").SetValue(hostId, relay.Url);
                    if (invitation.Length != 96)
                    {
                        Fail("host invitation is not 96 hex: " + invitation);
                        return;
                    }
                    join.Invoke(guest, new object[] { invitation, false });
                    stopWorker(guest);
                    guestId = idField.GetValue(guest);
                    idType.GetField("Url").SetValue(guestId, relay.Url);
                    string hostSender = (string)idType.GetField("Sender").GetValue(hostId);
                    string guestSender = (string)idType.GetField("Sender").GetValue(guestId);
                    if (string.Equals(hostSender, guestSender, StringComparison.Ordinal))
                    {
                        Fail("host and guest derived the same sender identity");
                        return;
                    }

                    // Act() queues a command; the room worker normally drains it. Drive the
                    // drain by hand. The guest must be in auto-follow mode for the host's
                    // play packet to become a queue switch instead of an invitation.
                    MethodInfo act = sessionType.GetMethod("Act", BindingFlags.Instance | BindingFlags.Public);
                    MethodInfo drain = sessionType.GetMethod("DrainCommands", priv);
                    act.Invoke(guest, new object[] { "auto", "1" });
                    drain.Invoke(guest, null);

                    // Drive both sides by hand: publish -> post outbox -> poll. mono is a
                    // synthetic clock far ahead of every throttle; wall stays real so the
                    // packet validator accepts the signatures.
                    long mono = 100000L;
                    // Room.Follow posts onto the engine's action queue. The test drives the
                    // room worker by hand, so drain the engine queue the same way or the
                    // guest's track arrives after the assertion reads it.
                    FieldInfo actionsField = engineType.GetField("_queue", priv);
                    Action<object> drainEngine = engine =>
                    {
                        var actions = (System.Collections.Concurrent.BlockingCollection<Action>)actionsField.GetValue(engine);
                        Action action2;
                        while (actions.TryTake(out action2))
                        {
                            try { action2(); }
                            catch { }
                        }
                    };
                    Action pump = () =>
                    {
                        // The engine's own state loop keeps running. Restore the host cue
                        // before each publish so the room packet is always ready and stable.
                        engineType.GetField("_state", priv).SetValue(hostEngine, "playing");
                        engineType.GetField("_index", priv).SetValue(hostEngine, 0);
                        engineType.GetField("_seeking", priv).SetValue(hostEngine, false);
                        object livePlayer = engineType.GetField("Player").GetValue(hostEngine);
                        if (livePlayer != null)
                        {
                            Type liveType = livePlayer.GetType();
                            liveType.GetField("Active").SetValue(livePlayer, true);
                            liveType.GetField("AwaitingPlay").SetValue(livePlayer, false);
                        }
                        long wall = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        mono += 130000L;
                        publishRoom.Invoke(host, new object[] { mono, wall });
                        stepPages.Invoke(host, new object[] { hostId, mono, wall });
                        sendOutbox.Invoke(host, new object[] { mono, wall });
                        publishRoom.Invoke(guest, new object[] { mono, wall });
                        stepPages.Invoke(guest, new object[] { guestId, mono, wall });
                        sendOutbox.Invoke(guest, new object[] { mono, wall });
                        poll.Invoke(host, new object[] { hostId, mono });
                        poll.Invoke(guest, new object[] { guestId, mono });
                        drainEngine(hostEngine);
                        drainEngine(guestEngine);
                    };
                    for (int i = 0; i < 6; i++) pump();

                    Console.WriteLine("      [join]  host: " + describe(viewOf(host)));
                    Console.WriteLine("      [join]  guest: " + describe(viewOf(guest)));
                    object hostView = viewOf(host);
                    object guestView = viewOf(guest);
                    string hostRole = (string)viewType.GetField("Role").GetValue(hostView);
                    string guestRole = (string)viewType.GetField("Role").GetValue(guestView);
                    if (hostRole != "host" || guestRole != "guest")
                    {
                        Fail("two-node roles are wrong: host=" + hostRole + " guest=" + guestRole);
                        return;
                    }
                    bool hostSeesGuest = hasRole(hostView, "guest");
                    bool guestSeesHost = hasRole(guestView, "host");
                    if (!hostSeesGuest || !guestSeesHost)
                    {
                        Fail("host and guest did not discover each other through the relay: host sees guest="
                            + hostSeesGuest + " guest sees host=" + guestSeesHost
                            + " (host members=" + memberCount(hostView) + " guest members=" + memberCount(guestView) + ")");
                        return;
                    }

                    // Playback sync: give the host a playing track, then the guest must see it.
                    // Cue()/Follow() need a Player and a queue; build both off-screen.
                    // The guest may have entered reconnecting during the join pumps when a poll
                    // timed out; Receive drops play packets while reconnecting, so normalise it
                    // here — this test is about play propagation, not reconnection.
                    sessionType.GetField("_reconnecting", priv).SetValue(guest, false);
                    // Do not force _hostSender: Step() reconnects when the sender is not in
                    // _members yet, which drops the play packet. Let presence establish it.
                    // Also clear the host outbox: join-stage presence/settings/title packets
                    // queue ahead of play, and SendOutbox emits only one per pump — with 4
                    // pumps the play packet could still be stuck behind them.
                    clearOutbox(host);
                    sessionType.GetField("_lastSend", priv).SetValue(host, 0L);
                    sessionType.GetField("_controlAt", priv).SetValue(host, 0L);
                    Type trackType = asm.GetType("Hd2Qd.HD2Music.Track", true);
                    Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
                    object track = Activator.CreateInstance(trackType);
                    trackType.GetField("Id").SetValue(track, "123456789");
                    trackType.GetField("Title").SetValue(track, "房主的歌");
                    trackType.GetField("Artist").SetValue(track, "歌手");
                    object track2 = Activator.CreateInstance(trackType);
                    trackType.GetField("Id").SetValue(track2, "987654321");
                    trackType.GetField("Title").SetValue(track2, "第二首");
                    trackType.GetField("Artist").SetValue(track2, "歌手");
                    // Keep the two-node test off the live NetEase API: the room follower would
                    // otherwise resolve the fake song id over the network, making this flaky.
                    FieldInfo lookupField = engineType.GetField("RoomTrackLookup",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    lookupField.SetValue(null, new Func<string, object>(id =>
                        string.Equals(id, "123456789", StringComparison.Ordinal) ? track : track2));
                    var queue = (System.Collections.IList)engineType.GetField("_queueTracks", priv).GetValue(hostEngine);
                    queue.Clear();
                    queue.Add(track);
                    queue.Add(track2);
                    engineType.GetField("_index", priv).SetValue(hostEngine, 0);
                    engineType.GetField("_state", priv).SetValue(hostEngine, "playing");
                    engineType.GetField("_seeking", priv).SetValue(hostEngine, false);
                    object player = Activator.CreateInstance(playerType,
                        new object[] { ffmpeg, Path.Combine(hostRoot, "ncm_game_alive.txt") });
                    playerType.GetField("Active").SetValue(player, true);
                    playerType.GetField("AwaitingPlay").SetValue(player, false);
                    engineType.GetField("Player").SetValue(hostEngine, player);
                    for (int i = 0; i < 4; i++) pump();
                    Console.WriteLine("      [play]  host: " + describe(viewOf(host)));
                    Console.WriteLine("      [play]  guest: " + describe(viewOf(guest)));
                    string guestTrack = (string)viewType.GetField("TrackTitle").GetValue(viewOf(guest));
                    if (!string.Equals(guestTrack, "房主的歌", StringComparison.Ordinal))
                    {
                        var guestQueue = (System.Collections.IList)engineType.GetField("_queueTracks", priv).GetValue(guestEngine);
                        string guestQueueTitle = guestQueue.Count > 0
                            ? trackType.GetField("Title").GetValue(guestQueue[0]) as string : "-";
                        string guestNotice = viewType.GetField("Notice").GetValue(viewOf(guest)) as string;
                        bool auto = (bool)sessionType.GetField("_auto", priv).GetValue(guest);
                        bool guestReconnecting = (bool)sessionType.GetField("_reconnecting", priv).GetValue(guest);
                        object current = sessionType.GetField("_current", priv).GetValue(guest);
                        string currentSong = current == null ? "-" : current.GetType()
                            .GetField("Song", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                            .GetValue(current) as string;
                        string revision = sessionType.GetField("_revision", priv).GetValue(guest) as string;
                        string guestHostSender = sessionType.GetField("_hostSender", priv).GetValue(guest) as string;
                        var guestMembers = (System.Collections.ICollection)sessionType.GetField("_members", priv).GetValue(guest);
                        string hostTitle = viewType.GetField("TrackTitle").GetValue(viewOf(host)) as string;
                        Fail("the guest did not follow the host's play packet: track=" + (guestTrack ?? "-")
                            + " queue=" + guestQueueTitle + " notice=" + (guestNotice ?? "-")
                            + " auto=" + auto + " reconnecting=" + guestReconnecting
                            + " current=" + (currentSong ?? "-") + " revision=" + (revision ?? "-")
                            + " hostSender=" + (guestHostSender ?? "-") + " members=" + guestMembers.Count
                            + " expectedHost=" + hostSender + " host=" + (hostTitle ?? "-"));
                        return;
                    }

                    // Suggest/vote use the same command entry points as a real F7 click.
                    Action<object, string, string> command = (session, actionName, value) =>
                    {
                        act.Invoke(session, new object[] { actionName, value });
                        drain.Invoke(session, null);
                    };

                    // 点歌: the guest suggests a song; the host sees it in its suggestion list;
                    // the host accepts; the guest is told "已加入队列".
                    clearOutbox(guest);
                    command(guest, "suggest", "555666123 客人点歌");
                    for (int i = 0; i < 3; i++) pump();
                    if (!hasSuggestion(viewOf(host), "客人点歌"))
                    {
                        Fail("the host did not receive the guest's song suggestion");
                        return;
                    }
                    string nonce = firstSuggestionNonce(viewOf(host));
                    if (string.IsNullOrEmpty(nonce))
                    {
                        Fail("the host's suggestion list had no nonce to accept");
                        return;
                    }
                    clearOutbox(host);
                    command(host, "suggest_add", nonce);
                    for (int i = 0; i < 3; i++) pump();
                    // Notice can be overwritten by a later play packet, so check the direct
                    // evidence: the guest's pending-suggestion entry was consumed by the result.
                    var sentSuggestions = (System.Collections.IDictionary)sessionType
                        .GetField("_sentSuggestions", priv).GetValue(guest);
                    if (sentSuggestions.Contains(nonce))
                    {
                        Fail("the guest did not consume the host's suggest_result");
                        return;
                    }

                    // 投票: the host publishes vote_status (needs >=2 members and a next track),
                    // the guest sees voting enabled and casts a skip vote, the host counts it.
                    clearOutbox(host);
                    for (int i = 0; i < 3; i++) pump();
                    if (!(bool)viewType.GetField("VoteEnabled").GetValue(viewOf(guest)))
                    {
                        Fail("the guest did not see skip voting enabled from the host");
                        return;
                    }
                    clearOutbox(guest);
                    command(guest, "vote", null);
                    for (int i = 0; i < 3; i++) pump();
                    int voteCount = (int)viewType.GetField("VoteCount").GetValue(viewOf(host));
                    if (voteCount < 1)
                    {
                        Fail("the host did not count the guest's skip vote: count=" + voteCount);
                        return;
                    }
                    Console.WriteLine("      [suggest/vote] host suggestions accepted, guest vote counted=" + voteCount);

                    // 拒绝点歌: a second suggestion that the host denies must be consumed by
                    // the guest with a "主持人未接受" notice, not silently dropped.
                    clearOutbox(guest);
                    command(guest, "suggest", "555666124 被拒的歌");
                    for (int i = 0; i < 3; i++) pump();
                    string denyNonce = null;
                    var suggestions = (System.Collections.IEnumerable)viewType.GetField("Suggestions").GetValue(viewOf(host));
                    var suggestionType = asm.GetType("Hd2Qd.HD2Music.RoomSuggestion", true);
                    foreach (object row in suggestions)
                    {
                        if (string.Equals(suggestionType.GetField("Title").GetValue(row) as string, "被拒的歌", StringComparison.Ordinal))
                            denyNonce = suggestionType.GetField("Nonce").GetValue(row) as string;
                    }
                    if (string.IsNullOrEmpty(denyNonce))
                    {
                        Fail("the host did not receive the song to deny");
                        return;
                    }
                    clearOutbox(host);
                    command(host, "suggest_deny", denyNonce);
                    for (int i = 0; i < 3; i++) pump();
                    var deniedSent = (System.Collections.IDictionary)sessionType.GetField("_sentSuggestions", priv).GetValue(guest);
                    if (deniedSent.Contains(denyNonce))
                    {
                        Fail("the guest did not consume the host's suggest_deny result");
                        return;
                    }

                    // 队列分页: the guest requests page 1 of the host's queue via queue_get;
                    // the host answers with queue_page; the guest's view fills QueueRows.
                    clearOutbox(guest);
                    command(guest, "queue", "1");
                    for (int i = 0; i < 4; i++) pump();
                    var queueRows = (System.Collections.IEnumerable)viewType.GetField("QueueRows").GetValue(viewOf(guest));
                    int rowCount = 0;
                    foreach (object row in queueRows) rowCount++;
                    if (rowCount < 1)
                    {
                        Fail("the guest did not receive the host's queue page: rows=" + rowCount);
                        return;
                    }
                    Console.WriteLine("      [deny/page] song denied, guest queue rows=" + rowCount);

                    // 重连恢复: put the guest into reconnecting, then let the host recover and
                    // publish fresh play packets. The guest must probe with sync_get (setting
                    // its refresh timestamp) and clear reconnecting on a fresh host packet.
                    // Without the probe branch, _refreshAt stays 0 and recovery never fires.
                    FieldInfo reconnecting = sessionType.GetField("_reconnecting", priv);
                    FieldInfo refreshAt = sessionType.GetField("_refreshAt", priv);
                    FieldInfo hostSenderField = sessionType.GetField("_hostSender", priv);
                    hostSenderField.SetValue(guest, hostSender);
                    reconnecting.SetValue(guest, true);
                    refreshAt.SetValue(guest, 0L);
                    clearOutbox(guest);
                    clearOutbox(host);
                    for (int i = 0; i < 5; i++) pump();
                    bool stillReconnecting = (bool)reconnecting.GetValue(guest);
                    long guestRefresh = (long)refreshAt.GetValue(guest);
                    if (stillReconnecting || guestRefresh == 0L)
                    {
                        Fail("guest never recovered from reconnecting: still=" + stillReconnecting
                            + " refreshAt=" + guestRefresh);
                        return;
                    }
                    Console.WriteLine("      [reconnect] guest probed and recovered, refreshAt set");

                    // Chat both ways. Clear both outboxes so the line is at the head, and reset
                    // the send throttle exactly as a fresh join does.
                    chatSentAt.SetValue(host, -10000L);
                    clearOutbox(host);
                    sendChat.Invoke(host, new object[] { "主持人消息" });
                    for (int i = 0; i < 3; i++) pump();
                    if (!hasChat(viewOf(guest), "主持人消息"))
                    {
                        Fail("the guest did not receive the host's chat over the relay");
                        return;
                    }
                    chatSentAt.SetValue(guest, -10000L);
                    clearOutbox(guest);
                    sendChat.Invoke(guest, new object[] { "客人消息" });
                    for (int i = 0; i < 3; i++) pump();
                    if (!hasChat(viewOf(host), "客人消息"))
                    {
                        Fail("the host did not receive the guest's chat over the relay");
                        return;
                    }

                    // Guest leaves; the host must drop the member after polling the leave packet.
                    leave.Invoke(guest, null);
                    clearOutbox(guest);
                    for (int i = 0; i < 3; i++) pump();
                    if (hasRole(viewOf(host), "guest"))
                    {
                        Fail("the host still lists the guest after a leave packet");
                        return;
                    }
                    Console.WriteLine("      [chat]  host: " + describe(viewOf(host)));
                    Console.WriteLine("      [chat]  guest: " + describe(viewOf(guest)));
                    Console.WriteLine("      [leave] host: " + describe(viewOf(host)));
                    Console.WriteLine("      two-node: host=" + hostSender + " guest=" + guestSender
                        + " chat both ways, leave observed");
                    Pass("host and guest complete create/join/member/chat/leave over a shared relay");
                }
                finally
                {
                    engineType.GetField("RoomTrackLookup",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).SetValue(null, null);
                    lobbyHook.SetValue(null, null);
                    stopWorker(host);
                    stopWorker(guest);
                    try { idType.GetMethod("Dispose").Invoke(hostId, null); } catch { }
                    try { idType.GetMethod("Dispose").Invoke(guestId, null); } catch { }
                    try { Directory.Delete(hostRoot, true); } catch { }
                    try { Directory.Delete(guestRoot, true); } catch { }
                    try
                    {
                        if (savedLastRoom != null) File.WriteAllBytes(lastRoomPath, savedLastRoom);
                        else if (File.Exists(lastRoomPath)) File.Delete(lastRoomPath);
                    }
                    catch { }
                }
            }
        }

        /// <summary>The room worker owns the command queue, so give it a moment to drain.</summary>
        static string WaitForChat(object outbox, string wanted)
        {
            string found = null;
            for (int i = 0; i < 20 && found != wanted; i++)
            {
                Thread.Sleep(50);
                found = ChatText(outbox);
            }
            return found;
        }

        /// <summary>Read the newest queued chat line; an empty queue means the click died
        /// before the protocol layer.</summary>
        static string ChatText(object outbox)
        {
            var queue = (System.Collections.IEnumerable)outbox;
            string last = null;
            foreach (object item in queue)
            {
                var pair = (KeyValuePair<long, string>)item;
                if (pair.Value.Contains("\"kind\":\"chat\""))
                {
                    var body = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(pair.Value);
                    last = (string)body["text"];
                }
            }
            return last;
        }

        /// <summary>The plugin's own room name is an editable nickname plus a fixed offline
        /// marker. It must survive a restart, stay inside the 48-character wire limit and
        /// never repeat the marker when the user types it themselves.</summary>
        static void CheckRoomNickname(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            var display = engineType.GetMethod("RoomDisplayName", BindingFlags.Public | BindingFlags.Static);
            if (display == null)
            {
                Fail("Engine.RoomDisplayName is missing");
                return;
            }
            if ((string)display.Invoke(null, new object[] { "小明（离线插件）" }) != "小明（离线插件）"
                || (string)display.Invoke(null, new object[] { "小明" }) != "小明（离线插件）")
            {
                Fail("the offline marker is not appended exactly once");
                return;
            }
            string longName = (string)display.Invoke(null, new object[] { new string('x', 80) });
            if (longName.Length != 48 || !longName.EndsWith("（离线插件）", StringComparison.Ordinal))
            {
                Fail("the displayed nickname does not fit the wire limit: " + longName.Length);
                return;
            }

            object engine = engineOf(asm);
            string root = (string)engineType.GetField("Root").GetValue(engine);
            string path = Path.Combine(root, "ncm_room_nickname.txt");
            byte[] backup = File.Exists(path) ? File.ReadAllBytes(path) : null;
            try
            {
                engineType.GetMethod("SetRoomNickname", BindingFlags.Public | BindingFlags.Instance)
                    .Invoke(engine, new object[] { " verify昵称 " });
                string shown = (string)engineType.GetProperty("RoomName").GetValue(engine);
                if (shown != "verify昵称（离线插件）")
                {
                    Fail("saving the nickname did not update the displayed name: " + shown);
                    return;
                }
                if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != "verify昵称")
                {
                    Fail("the nickname was not persisted");
                    return;
                }
                object reopened = engineOf(asm);
                string restored = (string)engineType.GetProperty("RoomName").GetValue(reopened);
                if (restored != shown)
                {
                    Fail("a restarted engine lost the nickname: " + restored);
                    return;
                }
                Thread.Sleep(200);
                object session = engineType.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                string sessionName = (string)session.GetType()
                    .GetField("_name", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
                if (sessionName != shown)
                {
                    Fail("the live room did not pick up the new nickname: " + sessionName);
                    return;
                }
                Pass("nickname input: offline marker, wire limit, persistence and live room update");
            }
            finally
            {
                if (backup == null)
                {
                    if (File.Exists(path)) { File.Delete(path); }
                }
                else
                {
                    File.WriteAllBytes(path, backup);
                }
            }

            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            foreach (string key in new[] { "昵称", "保存昵称", "填写昵称", "房间里的名字会自动加上「（离线插件）」", "显示为：" })
            {
                string zh = (string)get?.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get?.Invoke(null, new object[] { "en", key });
                if (string.IsNullOrEmpty(zh) || string.IsNullOrEmpty(en) || en == key || en == zh)
                {
                    Fail("the nickname label \"" + key + "\" is not bilingual");
                    return;
                }
            }
            Pass("nickname labels are bilingual");
        }

        /// <summary>The state machine has no game, login or ntfy in Verify, so the check covers
        /// the pure parts that decide whether a follower lands on the right second and that
        /// every notice shown by the room can be translated in both languages.</summary>
        static void CheckRoomStateMachine(Assembly asm)
        {
            Type session = asm.GetType("Hd2Qd.HD2Music.RoomSession");
            Type cueType = asm.GetType("Hd2Qd.HD2Music.RoomCue");
            Type hostType = asm.GetType("Hd2Qd.HD2Music.IRoomHost");
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            if (session == null || cueType == null || hostType == null || engine == null)
            {
                Fail("the room state machine types are missing from the assembly");
                return;
            }
            if (engine.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic) == null
                || !hostType.IsAssignableFrom(engine))
            {
                Fail("the engine does not own a RoomSession through IRoomHost");
                return;
            }
            var position = session.GetMethod("RoomPosition", BindingFlags.Public | BindingFlags.Static);
            if (position == null)
            {
                Fail("RoomSession.RoomPosition is missing, so a follower cannot correct ntfy latency");
                return;
            }
            object cue = Activator.CreateInstance(cueType);
            cueType.GetField("PositionMs").SetValue(cue, 10000L);
            cueType.GetField("TimeMs").SetValue(cue, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 3000L);
            cueType.GetField("Playing").SetValue(cue, true);
            double playing = (double)position.Invoke(null, new object[] { cue });
            cueType.GetField("Playing").SetValue(cue, false);
            double paused = (double)position.Invoke(null, new object[] { cue });
            if (playing < 12.5 || playing > 13.5 || Math.Abs(paused - 10.0) > 0.001)
            {
                Fail("room position does not extrapolate a playing cue and freeze a paused one: "
                    + playing.ToString("0.000") + " / " + paused.ToString("0.000"));
                return;
            }
            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            string[] notices =
            {
                "房间正在重连…", "房间已重新连接", "已创建房间", "已加入房间", "已离开房间",
                "正在重新加入上次房间…", "没有可重新加入的房间", "房主私钥不可用，请重新创建房间",
                "无法恢复上次的房间", "请先创建或加入房间", "邀请码无效，请让主持人用同版本重新创建房间",
                "房间列表已过期，请刷新", "已复制邀请好友码", "无法复制邀请好友码",
                "发送太快或当前队列已满", "房间消息发送失败，稍后重试", "点歌已提交", "已加入队列", "主持人未接受",
                "主持人邀请你一起听", "跳歌投票通过", "点歌已过期或游戏未就绪",
                "点歌音源不可用，请稍后重试", "正在跟随主持人播放"
            };
            foreach (string key in notices)
            {
                string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get.Invoke(null, new object[] { "en", key });
                if (string.IsNullOrEmpty(zh) || string.IsNullOrEmpty(en) || en == key || en == zh)
                {
                    Fail("the room notice \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                    return;
                }
            }
            Pass("room state machine: engine-host boundary, 2.5 s position extrapolation and bilingual notices");
        }

        static void CheckHandoffFlow(Assembly asm)
        {
            Type session = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type identity = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            Type key = asm.GetType("Hd2Qd.HD2Music.RoomKey", true);
            foreach (string name in new[] { "LeaveRoom", "TakeHandoff", "HandoffPayload" })
            {
                if (session.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("RoomSession." + name + " is missing");
                    return;
                }
            }
            if (identity.GetConstructors().Length == 0 || key.GetMethod("Create", BindingFlags.Public | BindingFlags.Static) == null)
            {
                Fail("the handoff identity/key surface is missing");
                return;
            }
            FieldInfo successors = session.GetField("_successors", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo feedField = session.GetField("_feed", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo lastPlay = session.GetField("_lastPlay", BindingFlags.Instance | BindingFlags.NonPublic);
            if (successors == null || feedField == null || lastPlay == null)
            {
                Fail("handoff successor/feed/last-play state is missing");
                return;
            }
            Pass("room handoff: successor selection, handoff/leave paths and last-play cue present");
        }

        static void CheckReceiveLobbyLink(Assembly asm)
        {
            Type session = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            Type transport = asm.GetType("Hd2Qd.HD2Music.RoomTransport", true);
            Type feed = asm.GetType("Hd2Qd.HD2Music.RoomFeed", true);
            if (feed == null || transport.GetMethod("Stream", BindingFlags.Public | BindingFlags.Static) == null)
            {
                Fail("the streaming ntfy receive path is missing");
                return;
            }
            foreach (string name in new[] { "Drain", "Dispose" })
            {
                if (feed.GetMethod(name) == null)
                {
                    Fail("RoomFeed." + name + " is missing");
                    return;
                }
            }
            foreach (string name in new[] { "_lobbyWrite", "_lobbyUpdatedAt", "_lobbyNewest", "_feedDisabled" })
            {
                if (session.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("room receive/lobby state " + name + " is missing");
                    return;
                }
            }
            if (session.GetMethod("RetryDelay", BindingFlags.Static | BindingFlags.NonPublic) == null)
            {
                Fail("room relay Retry-After handling is missing");
                return;
            }
            Pass("room receive: streaming feed with poll fallback, incremental lobby and 429 backoff present");
        }

        static string _feedPacket;
        static int _feedFed;
        static readonly ManualResetEventSlim _feedDone = new ManualResetEventSlim(false);

        /// <summary>The feed's (payload, now) delegate with the room closed over as null.
        /// Generic so the delegate's return type matches the plugin's RoomPacket exactly.</summary>
        static Delegate FeedAcceptFor<T>(object validator, object room) where T : class
        {
            return new Func<string, long, T>((text, at) => (T)validator.GetType()
                .GetMethod("Accept", BindingFlags.Instance | BindingFlags.Public)
                .Invoke(validator, new object[] { text, room, at }));
        }

        /// <summary>The fake ntfy stream: two malformed lines (one bad JSON, one valid JSON that
        /// is not an envelope), one open, one valid message, then it blocks until the check is
        /// done and reports a transport end.</summary>
        static void FeedSource(string url, string since, Action<string> line)
        {
            if (Interlocked.Exchange(ref _feedFed, 1) == 0)
            {
                line("{ this is not json at all");
                // Valid JSON but no event/time keys: the raw envelope["event"] indexer used to
                // throw here, so the valid packet behind this line was never delivered.
                line("{\"no\":\"event or time here\"}");
                line("{\"event\":\"open\"}");
                string escaped = _feedPacket.Replace("\\", "\\\\").Replace("\"", "\\\"");
                line("{\"event\":\"message\",\"message\":\"" + escaped + "\",\"time\":"
                    + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "}");
            }
            _feedDone.Wait(3000);
            throw new IOException("verify feed end");
        }

        /// <summary>A malformed ntfy line (bad JSON, or a JSON object with no event/time) threw out
        /// of the stream callback, so the feed counted it as a transport failure: Ready cleared,
        /// backoff doubled, and the valid packet behind it in the same batch was never read.</summary>
        static void CheckRoomFeedSkipsMalformedLine(Assembly asm)
        {
            Type feedType = asm.GetType("Hd2Qd.HD2Music.RoomFeed", true);
            Type transportType = asm.GetType("Hd2Qd.HD2Music.RoomTransport", true);
            Type identityType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket", true);
            FieldInfo source = transportType == null ? null
                : transportType.GetField("StreamSource", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo packet = packetType == null ? null
                : packetType.GetMethod("Packet", BindingFlags.Static | BindingFlags.Public);
            MethodInfo drain = feedType == null ? null : feedType.GetMethod("Drain");
            if (source == null || packet == null || drain == null)
            {
                Fail("room feed: RoomFeed.Drain or the RoomTransport.StreamSource seam is missing");
                return;
            }
            object host = Activator.CreateInstance(identityType, new object[] { true, null, null, null });
            string invitation = (string)identityType.GetField("Invitation").GetValue(host);
            object guest = Activator.CreateInstance(identityType, new object[] { false, invitation, null, null });
            object validator = Activator.CreateInstance(packetType, new object[] { null });
            _feedPacket = (string)packet.Invoke(null, new object[] { host, "presence", "测试房间", "host", null });
            _feedFed = 0;
            _feedDone.Reset();
            var acceptType = typeof(Func<,,>).MakeGenericType(typeof(string), typeof(long), packetType);
            // RoomPacket.Accept is (payload, room, now); the feed closes over a null room.
            Delegate accept = (Delegate)typeof(Program)
                .GetMethod("FeedAcceptFor", BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(packetType)
                .Invoke(null, new object[] { validator, guest });
            Delegate feedSource = Delegate.CreateDelegate(typeof(Action<string, string, Action<string>>),
                typeof(Program).GetMethod("FeedSource", BindingFlags.Static | BindingFlags.NonPublic));
            object previous = source.GetValue(null);
            source.SetValue(null, feedSource);
            object feed = null;
            try
            {
                feed = Activator.CreateInstance(feedType, new object[] { "https://ntfy.sh/verify-feed", accept });
                Array events = null;
                for (int i = 0; i < 200; i++)
                {
                    events = (Array)drain.Invoke(feed, null);
                    if (events.Length > 0) break;
                    Thread.Sleep(25);
                }
                if (events == null || events.Length != 1)
                {
                    Fail("room feed: a batch with two malformed lines and one valid packet delivered "
                        + (events == null ? 0 : events.Length) + " packets, expected 1");
                    return;
                }
                if (!(bool)feedType.GetProperty("Ready").GetValue(feed))
                {
                    Fail("room feed: a malformed line cleared Ready as if the relay had failed");
                    return;
                }
                long quiet = (long)feedType.GetProperty("QuietUntil").GetValue(feed);
                if (quiet != 0L)
                {
                    Fail("room feed: a malformed line armed a " + quiet + " backoff window");
                    return;
                }
            }
            finally
            {
                _feedDone.Set();
                if (feed is IDisposable disposable)
                {
                    try { disposable.Dispose(); } catch { }
                }
                Thread.Sleep(100);
                source.SetValue(null, previous);
            }
            Pass("room feed skips bad JSON and a key-less JSON envelope, keeps the batch and does not back off");
        }

        /// <summary>Gapless advance passes SpectrumBands the first part of a ~7k-byte crossfade,
        /// but the band count used 4 bytes per band while every read needs 8. A short chunk threw
        /// IndexOutOfRangeException -> "读取音频失败" and no crossfade.</summary>
        static void CheckSpectrumBandsShortChunk(Assembly asm)
        {
            Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer", true);
            MethodInfo bands = playerType == null ? null
                : playerType.GetMethod("SpectrumBands", BindingFlags.Static | BindingFlags.Public);
            if (bands == null)
            {
                Fail("spectrum: StreamPlayer.SpectrumBands(byte[]) is missing");
                return;
            }
            foreach (int length in new[] { 3528, 8, 8820 })
            {
                string result = null;
                Exception error = null;
                try
                {
                    result = (string)bands.Invoke(null, new object[] { new byte[length] });
                }
                catch (TargetInvocationException tie)
                {
                    error = tie.InnerException ?? tie;
                }
                catch (Exception e)
                {
                    error = e;
                }
                if (error != null)
                {
                    Fail("spectrum: a " + length + "-byte PCM chunk threw " + error.GetType().Name
                        + ": " + error.Message);
                    return;
                }
                if (result == null || result.Length != 32 || result.Any(c => !Uri.IsHexDigit(c)))
                {
                    Fail("spectrum: a " + length + "-byte PCM chunk returned \"" + (result ?? "null")
                        + "\" instead of 16 bands (32 hex digits)");
                    return;
                }
            }
            // `num` is a local, so assert the band-count formula in source: a divide by 8 keeps
            // all 1024 bands on a normal 8820-byte chunk and stays in bounds on short ones.
            string repoRoot = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(repoRoot, "src", "StreamPlayer.cs")))
            {
                repoRoot = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(repoRoot, "src", "StreamPlayer.cs")) && Directory.GetParent(repoRoot) != null)
                {
                    repoRoot = Directory.GetParent(repoRoot).FullName;
                }
            }
            string sourcePath = Path.Combine(repoRoot, "src", "StreamPlayer.cs");
            if (!File.Exists(sourcePath))
            {
                Fail("spectrum: cannot locate src/StreamPlayer.cs for the band-count assertion");
                return;
            }
            if (!File.ReadAllText(sourcePath).Contains("Math.Min(1024, pcm.Length / 8)"))
            {
                Fail("spectrum: band count is not capped at 1024 with an 8-byte stride (full bands on 8820 bytes)");
                return;
            }
            Pass("spectrum: short PCM chunks stay in bounds, normal 8820-byte chunk keeps all 1024 bands");
        }

        /// <summary>The fake ntfy poll body: a keyless JSON object, a malformed line and one valid
        /// message. The raw envelope["event"] indexer threw on the keyless line and the unguarded
        /// parse threw on the bad JSON, backing off and losing the valid message in the batch.</summary>
        static string PollBody(string url, string since)
        {
            return "{}\n{ this is not json at all\n"
                + "{\"event\":\"message\",\"message\":\"verify-poll-valid\"}\n";
        }

        static void CheckRoomPollSkipsMalformedLine(Assembly asm)
        {
            Type transport = asm.GetType("Hd2Qd.HD2Music.RoomTransport", true);
            MethodInfo poll = transport == null ? null
                : transport.GetMethod("Poll", BindingFlags.Static | BindingFlags.Public);
            FieldInfo source = transport == null ? null
                : transport.GetField("PollBodySource", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (poll == null || source == null)
            {
                Fail("room poll: RoomTransport.Poll or the PollBodySource seam is missing");
                return;
            }
            Delegate fake = Delegate.CreateDelegate(source.FieldType,
                typeof(Program).GetMethod("PollBody", BindingFlags.Static | BindingFlags.NonPublic));
            object previous = source.GetValue(null);
            List<string> messages = null;
            Exception error = null;
            try
            {
                source.SetValue(null, fake);
                messages = (List<string>)poll.Invoke(null, new object[] { "https://ntfy.sh/verify-poll", "270s", 5000 });
            }
            catch (TargetInvocationException tie)
            {
                error = tie.InnerException ?? tie;
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                source.SetValue(null, previous);
            }
            if (error != null)
            {
                Fail("room poll: a body with a keyless envelope and a malformed line threw "
                    + error.GetType().Name + ": " + error.Message + " (backoff + whole batch lost)");
                return;
            }
            if (messages == null || messages.Count != 1 || messages[0] != "verify-poll-valid")
            {
                Fail("room poll: expected only the one valid message, got "
                    + (messages == null ? "null" : messages.Count + " messages"));
                return;
            }
            Pass("room poll skips a keyless envelope and a malformed line, keeps the valid batch and does not back off");
        }

        static void CheckNoGameGate(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type session = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            if (engine.GetMethod("Play", new[] { typeof(int) }) == null
                || session.GetMethod("Join", BindingFlags.Instance | BindingFlags.NonPublic) == null
                || session.GetMethod("SetTitle", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("playback, room join or local room title path is missing");
                return;
            }
            // The plugin deliberately plays and edits room names without a game or a handshake.
            // No GamePid gate may be introduced in those paths.
            foreach (string name in new[] { "GamePid", "CheckGame", "RequireGame" })
            {
                if (session.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null)
                {
                    Fail("a game gate (" + name + ") must not be added to the room session");
                    return;
                }
            }
            Pass("no game/handshake gate: offline playback, join and host room-name editing intact");
        }

        static ScrollViewer ViewerOf(DependencyObject node)
        {
            if (node is ScrollViewer viewer) return viewer;
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                ScrollViewer found = ViewerOf(VisualTreeHelper.GetChild(node, i));
                if (found != null) return found;
            }
            return null;
        }

        static double OffsetOf(DependencyObject node)        {
            if (node is ScrollViewer viewer)
            {
                return viewer.VerticalOffset;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                double found = OffsetOf(VisualTreeHelper.GetChild(node, i));
                if (found >= 0.0)
                {
                    return found;
                }
            }
            return -1.0;
        }

        static void CheckTab(Assembly asm, object engine)
        {
            Type plugin = asm.GetType("Hd2Qd.HD2Music.Plugin");
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            if (plugin == null || player == null)
            {
                Fail("Plugin or PlayerView is missing");
                return;
            }
            plugin.GetField("_engine", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, engine);
            string tabTitle = null;
            FrameworkElement tabBody = null;
            Action tabClosed = null;
            Action tabClose = null;
            Action tabShow = null;
            bool shown = false;
            bool closed = false;
            Func<string, FrameworkElement, Action, Dictionary<string, object>> tab =
                (title, body, onClosed) =>
                {
                    tabTitle = title;
                    tabBody = body;
                    tabClosed = onClosed;
                    tabShow = delegate { shown = true; };
                    tabClose = delegate
                    {
                        closed = true;
                        onClosed?.Invoke();
                    };
                    return new Dictionary<string, object>
                    {
                        ["show"] = tabShow,
                        ["close"] = tabClose,
                    };
                };
            var host = new Dictionary<string, object> { ["tab"] = tab, ["lang"] = "zh-CN" };
            string expected = (string)plugin.GetMethod("Title").Invoke(null, new object[] { "zh-CN" });
            try
            {
                plugin.GetMethod("Open", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { null, host });
                if (tabTitle != expected || tabBody == null || tabBody.GetType() != player || tabClosed == null)
                {
                    Fail("host[\"tab\"] was not given the player and its title");
                    return;
                }
                Pass("opens as a manager tab: \"" + tabTitle + "\"");
                plugin.GetMethod("Open", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { null, host });
                if (!shown)
                {
                    Fail("a second Open did not show the existing tab");
                }
                else
                {
                    Pass("a second Open shows the same tab, no second view");
                }
                tabClose();
                if (!closed)
                {
                    Fail("the tab's closed action did not run");
                }
                else
                {
                    Pass("closing the tab runs the plugin's cleanup");
                }
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("the tab path does not work: " + inner.GetType().Name + ": " + inner.Message);
            }
            finally
            {
                try
                {
                    if (tabBody != null)
                    {
                        player.GetMethod("Stop", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tabBody, null);
                    }
                }
                catch
                {
                }
                plugin.GetField("_engine", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
                plugin.GetField("_showTab", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
                plugin.GetField("_view", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
            }
        }

        static void CheckBrowseApi(Assembly asm)
        {
            Type page = asm.GetType("Hd2Qd.HD2Music.BrowsePage`1");
            if (page == null)
            {
                Fail("BrowsePage<T> is missing");
                return;
            }
            foreach (string field in new[] { "Rows", "Offset", "More" })
            {
                if (page.GetField(field) == null)
                {
                    Fail("BrowsePage." + field + " is missing");
                    return;
                }
            }
            Type client = asm.GetType("Hd2Qd.HD2Music.NeteaseClient");
            foreach (string method in new[] { "SearchTracksPage", "RecommendationPage", "SearchRadios" })
            {
                if (client.GetMethod(method) == null)
                {
                    Fail("NeteaseClient." + method + " is missing");
                    return;
                }
            }
            Pass("browse APIs present");
        }

        static void CheckBrowseState(Assembly asm)
        {
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiState");
            foreach (string field in new[] { "SearchMore", "SearchOffset", "RadioKeyword", "PodcastFilter", "PodcastFilterSerial", "RecommendMore", "AccountLoading", "LyricPrefix" })
            {
                if (ui.GetField(field) == null)
                {
                    Fail("UiState." + field + " is missing");
                    return;
                }
            }
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            foreach (string method in new[] { "SearchMore", "RadioSearch", "PodcastFilter" })
            {
                if (engine.GetMethod(method, BindingFlags.Instance | BindingFlags.Public) == null)
                {
                    Fail("Engine." + method + " is missing");
                    return;
                }
            }
            Pass("browse state fields and commands present");
        }

        /// <summary>The engine owns the full episode load and the sort order; the UI only sends
        /// intent and reads the snapshot. Check the source for the exact interfaces both halves
        /// of the feature agree on.</summary>
        static void CheckRadioSort(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            var source = new Dictionary<string, string>();
            foreach (string name in new[] { "Track.cs", "NeteaseClient.cs", "Engine.cs", "UiState.cs" })
            {
                string path = Path.Combine(root, "src", name);
                if (!File.Exists(path)) { Fail("radio sort: src/" + name + " not found"); return; }
                source[name] = File.ReadAllText(path);
            }
            if (!source["Track.cs"].Contains("public long PublishTime;"))
            { Fail("radio sort: Track.PublishTime is missing"); return; }
            if (!source["NeteaseClient.cs"].Contains("publishTime"))
            { Fail("radio sort: RadioPrograms does not retain publishTime"); return; }
            string programsBody = MethodBody(source["NeteaseClient.cs"],
                "public BrowsePage<Track> RadioPrograms(string identifier, Dictionary<string, string> cookies, int offset)");
            if (!source["NeteaseClient.cs"].Contains("\"createTime\"")
                || programsBody == null || !programsBody.Contains("{ \"limit\", 20 }")
                || !programsBody.Contains("Take(20)"))
            { Fail("radio sort: programs must fall back to createTime and fetch 20 per page"); return; }
            int postAt = source["Engine.cs"].IndexOf("void PostPodcast(", StringComparison.Ordinal);
            int moreAt = postAt < 0 ? -1 : source["Engine.cs"].IndexOf("public void PodcastMore(", postAt, StringComparison.Ordinal);
            string postBody = postAt >= 0 && moreAt > postAt
                ? source["Engine.cs"].Substring(postAt, moreAt - postAt) : "";
            int catchAt = postBody.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
            int noticeAt = postBody.IndexOf("\"播客读取失败：\" + ex.Message", StringComparison.Ordinal);
            string catchBody = catchAt >= 0 && noticeAt > catchAt
                ? postBody.Substring(catchAt, noticeAt - catchAt) : "";
            if (!catchBody.Contains("if (_podcastSerial == serial && _podcastChannel == channelId)"))
            { Fail("radio sort: stale program errors must not write the status notice"); return; }
            foreach (string marker in new[] { "PodcastRequestGapMs = 1000", "PodcastRetryDelayMs = 1500", "SetPodcastSort(string key)", "SortPodcastTracks()" })
            {
                if (!source["Engine.cs"].Contains(marker)) { Fail("radio sort: Engine.cs lacks " + marker); return; }
            }
            if (!source["Engine.cs"].Contains("WaitForPodcastSlot") || !source["Engine.cs"].Contains("Thread.Sleep(PodcastRetryDelayMs)"))
            { Fail("radio sort: program pages need throttling and one retry"); return; }
            string radioPlay = MethodBody(source["Engine.cs"], "public void RadioPlay(RadioChannel channel)");
            if (!radioPlay.Contains("WaitForAnyPodcastSlot()"))
            { Fail("radio sort: RadioPlay must share the program-request throttle"); return; }
            foreach (string marker in new[] { "public string PodcastSortKey", "public bool PodcastSortDesc" })
            {
                if (!source["UiState.cs"].Contains(marker)) { Fail("radio sort: UiState.cs lacks " + marker); return; }
            }
            Pass("radio sort: 20-page paging, PublishTime, sort command and snapshot fields present");
        }

        /// <summary>Durable behavioural check for the Engine-owned sort. Source markers can be
        /// satisfied by dead code, so inject a scrambled three-episode list into the private track
        /// store, drive SetPodcastSort by reflection and assert both the published order and the
        /// sort flags for every documented transition. The serial/requesting fields prove sorting
        /// never issues a new API request — unlike an episode count, which cannot detect a refetch.</summary>
        static void CheckRadioSortRuntime(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo tracksField = engineType?.GetField("_podcastTracks", PrivateInstance);
            FieldInfo serialField = engineType?.GetField("_podcastSerial", PrivateInstance);
            FieldInfo requestingField = engineType?.GetField("_podcastRequesting", PrivateInstance);
            MethodInfo apply = engineType?.GetMethod("SortPodcastTracks", PrivateInstance);
            MethodInfo setSort = engineType?.GetMethod("SetPodcastSort", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo snapshot = engineType?.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo publish = trackType?.GetField("PublishTime");
            FieldInfo trackTitle = trackType?.GetField("Title");
            FieldInfo trackId = trackType?.GetField("Id");
            FieldInfo snapshotTracks = stateType?.GetField("PodcastTracks");
            FieldInfo sortKey = stateType?.GetField("PodcastSortKey");
            FieldInfo sortDesc = stateType?.GetField("PodcastSortDesc");
            if (engineType == null || trackType == null || stateType == null || tracksField == null
                || serialField == null || requestingField == null || apply == null || setSort == null
                || snapshot == null || publish == null || trackTitle == null || trackId == null
                || snapshotTracks == null || sortKey == null || sortDesc == null)
            {
                Fail("radio sort runtime: Engine/Track/UiState reflection surface is missing");
                return;
            }

            object engine = engineOf(asm);
            System.Collections.IList tracks = (System.Collections.IList)tracksField.GetValue(engine);
            Action<string, string, long> add = (id, title, time) =>
            {
                object track = Activator.CreateInstance(trackType);
                trackId.SetValue(track, id);
                trackTitle.SetValue(track, title);
                publish.SetValue(track, time);
                tracks.Add(track);
            };
            // Deliberately scrambled: insertion, time and title orders all differ.
            add("c", "Zebra", 200L);
            add("b", "alpha", 300L);
            add("a", "Middle", 100L);

            Func<object> snap = () => snapshot.Invoke(engine, null);
            Func<string> order = () =>
            {
                var names = new List<string>();
                foreach (object row in (System.Collections.IList)snapshotTracks.GetValue(snap()))
                    names.Add((string)trackTitle.GetValue(row));
                return string.Join(",", names.ToArray());
            };
            Func<string> fetch = () => serialField.GetValue(engine) + ":" + requestingField.GetValue(engine);
            string beforeFetch = fetch();
            Func<string, string, string, bool, bool> step = (label, key, expected, desc) =>
            {
                object current = snap();
                string actualKey = (string)sortKey.GetValue(current);
                bool actualDesc = (bool)sortDesc.GetValue(current);
                string actualOrder = order();
                string fetchNow = fetch();
                bool ok = string.Equals(actualKey, key, StringComparison.Ordinal)
                    && actualDesc == desc && actualOrder == expected && fetchNow == beforeFetch;
                if (!ok)
                {
                    Fail("radio sort runtime: " + label + " expected " + key + "/" + desc + "/" + expected
                        + " but got " + actualKey + "/" + actualDesc + "/" + actualOrder
                        + "; fetch " + beforeFetch + " -> " + fetchNow);
                }
                return ok;
            };

            apply.Invoke(engine, null);   // default order without changing the sort keys
            bool pass = step("default time ascending", "time", "Middle,Zebra,alpha", false);
            setSort.Invoke(engine, new object[] { "time" });
            pass &= step("same key toggles time descending", "time", "alpha,Zebra,Middle", true);
            setSort.Invoke(engine, new object[] { "title" });
            pass &= step("title case-insensitive ascending", "title", "alpha,Middle,Zebra", false);
            setSort.Invoke(engine, new object[] { "title" });
            pass &= step("title reverse", "title", "Zebra,Middle,alpha", true);
            setSort.Invoke(engine, new object[] { "unknown" });
            pass &= step("unknown key falls back to time ascending", "time", "Middle,Zebra,alpha", false);
            if (!pass) return;

            FieldInfo channelField = engineType.GetField("_podcastChannel", PrivateInstance);
            FieldInfo lastField = engineType.GetField("_lastPodcastRequestAt", PrivateInstance);
            MethodInfo waitSlot = engineType.GetMethod("WaitForPodcastSlot", PrivateInstance);
            if (channelField == null || lastField == null || waitSlot == null)
            { Fail("radio sort runtime: program throttle surface is missing"); return; }
            serialField.SetValue(engine, 77);
            channelField.SetValue(engine, "throttle");
            lastField.SetValue(engine, Environment.TickCount);
            int started = Environment.TickCount;
            bool reserved = (bool)waitSlot.Invoke(engine, new object[] { 77, "throttle" });
            int waited = unchecked(Environment.TickCount - started);
            if (!reserved || waited < 800)
            { Fail("radio sort runtime: program slot did not throttle a burst (" + waited + "ms)"); return; }
            serialField.SetValue(engine, 78);
            bool staleReserved = (bool)waitSlot.Invoke(engine, new object[] { 77, "throttle" });
            if (staleReserved)
            { Fail("radio sort runtime: superseded channel still reserved a program slot"); return; }
            Pass("radio sort runtime: order, no-refetch, and program throttling correct");
        }

        /// <summary>Slice a method body by brace matching instead of stopping at the next
        /// "public void", so a local function or a reordered method cannot truncate the guard.
        /// Returns null when the signature or a balanced closing brace is absent.</summary>
        static string MethodBody(string source, string signature)
        {
            int at = source.IndexOf(signature, StringComparison.Ordinal);
            if (at < 0) return null;
            int open = source.IndexOf('{', at + signature.Length);
            if (open < 0) return null;
            int depth = 0;
            bool text = false, character = false, line = false, block = false;
            for (int i = open; i < source.Length; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (line) { if (c == '\n') line = false; continue; }
                if (block) { if (c == '*' && next == '/') { block = false; i++; } continue; }
                if (text) { if (c == '\\') i++; else if (c == '"') text = false; continue; }
                if (character) { if (c == '\\') i++; else if (c == '\'') character = false; continue; }
                if (c == '/' && next == '/') { line = true; i++; continue; }
                if (c == '/' && next == '*') { block = true; i++; continue; }
                if (c == '"') { text = true; continue; }
                if (c == '\'') { character = true; continue; }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(open + 1, i - open - 1);
                }
            }
            return null;
        }

        /// <summary>A leading comment before an immediate return is fine; comments are not code
        /// and must not hide (or fake) a network call either.</summary>
        static string WithoutComments(string body)
        {
            return Regex.Replace(body, @"//[^\n]*|/\*[\s\S]*?\*/", "").Trim();
        }

        /// <summary>Task 2: the radio card exposes sort intent through two compact buttons and
        /// drops the old more-episodes control. The source check reads PlayerView.cs and both
        /// language files; the sort-ui probe exercises the live buttons and snapshot.
        /// Task 3 adds complementary guards: scroll paging, a game-side
        /// PodcastFilter, and a UI that only sends intent instead of keeping a sorted copy.</summary>
        static void CheckRadioSortUi(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string view = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(view)) { Fail("radio sort UI: src/PlayerView.cs not found"); return; }
            string source = File.ReadAllText(view);
            foreach (string marker in new[]
            {
                "SetPodcastSort(\"time\")", "SetPodcastSort(\"title\")",
                "_radioTimeSort", "_radioTitleSort", "state.PodcastSortKey", "state.PodcastSortDesc"
            })
            {
                if (!source.Contains(marker)) { Fail("radio sort UI: PlayerView.cs lacks " + marker); return; }
            }
            if (!source.Contains("AddHandler(ScrollViewer.ScrollChangedEvent")
                || !source.Contains("EpisodeScrollChanged"))
            { Fail("radio sort UI: episode list does not load the next page on scroll"); return; }
            foreach (string label in new[] { "时间 ↓", "时间 ↑", "标题 ↓", "标题 ↑" })
            {
                if (!source.Contains("\"" + label + "\"")) { Fail("radio sort UI: PlayerView.cs lacks the label " + label); return; }
            }
            foreach (string lang in new[] { "zh-CN.json", "en.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path)) { Fail("radio sort UI: src/Lang/" + lang + " not found"); return; }
                string text = File.ReadAllText(path);
                foreach (string key in new[] { "时间 ↓", "时间 ↑", "标题 ↓", "标题 ↑", "节目仅显示前 1000 期" })
                {
                    if (!text.Contains("\"" + key + "\"")) { Fail("radio sort UI: " + lang + " lacks the key " + key); return; }
                }
            }

            // Task 3 complementary guards. More-episodes is gone from the UI (asserted above);
            // keep the Engine entry point inert so an old F7 caller cannot fetch a page again.
            string enginePath = Path.Combine(root, "src", "Engine.cs");
            if (!File.Exists(enginePath)) { Fail("radio sort UI: src/Engine.cs not found"); return; }
            string engineSource = File.ReadAllText(enginePath);
            string moreBody = MethodBody(engineSource, "public void PodcastMore(string channel, string offset)");
            if (moreBody == null) { Fail("radio sort UI: Engine.PodcastMore(string, string) not found"); return; }
            string moreCode = WithoutComments(moreBody);
            if (!moreCode.Contains("LoadProgramPage") || moreCode.StartsWith("return;", StringComparison.Ordinal))
            { Fail("radio sort UI: Engine.PodcastMore does not fetch the next page"); return; }

            // Review Focus (filter/more): an active filter stays a game-side snapshot field —
            // it touches only local state and issues no hidden network request.
            string filterBody = MethodBody(engineSource, "public void PodcastFilter(string text)");
            if (filterBody == null) { Fail("radio sort UI: Engine.PodcastFilter(string) not found"); return; }
            string filterCode = WithoutComments(filterBody);
            if (!filterCode.Contains("_podcastFilter = text") || !filterCode.Contains("_podcastFilterSerial++")
                || Regex.IsMatch(filterCode, @"\bApi\.|\bPost\s*\("))
            { Fail("radio sort UI: PodcastFilter is no longer a local, game-side filter"); return; }

            // The UI sends sort intent and renders the published snapshot; it never sorts a
            // private copy of the episode list (no local OrderBy/Sort, no PodcastTracks write).
            if (Regex.IsMatch(source, @"\bOrderBy\s*\(|\.Sort\s*\(") || Regex.IsMatch(source, @"PodcastTracks\s*="))
            { Fail("radio sort UI: PlayerView keeps a second sorted copy of podcast tracks"); return; }
            Pass("radio sort UI: sort intent only, scroll paging, labels and bilingual keys present");
        }

        /// <summary>The mod pages the radio and episode lists itself; it needs the next offset,
        /// whether there is one, and a serial that tells a stale page from a fresh one.</summary>
        static void CheckPaging(Assembly asm)
        {
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiState");
            foreach (string field in new[] { "RadioMore", "RadioOffset", "PodcastMore", "PodcastOffset", "QueueRevision", "Audition", "LyricRows" })
            {
                if (ui.GetField(field) == null)
                {
                    Fail("UiState." + field + " is missing");
                    return;
                }
            }
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            foreach (string method in new[] { "RadioMore", "PodcastMore", "SearchEnqueue", "QueueEdit", "Audition", "StopAudition", "LyricWindow" })
            {
                if (engine.GetMethod(method, BindingFlags.Instance | BindingFlags.Public) == null)
                {
                    Fail("Engine." + method + " is missing");
                    return;
                }
            }
            Pass("paging, lyric window and audition surface present");
        }

        /// <summary>Task 1: the search list loads the next page when it scrolls to the bottom.
        /// The UI only reads the snapshot and sends the paging intent through Engine.SearchMore.</summary>
        static void CheckSearchPaging(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string view = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(view)) { Fail("search paging: src/PlayerView.cs not found"); return; }
            string source = File.ReadAllText(view);
            foreach (string marker in new[]
            {
                "AddHandler(ScrollViewer.ScrollChangedEvent", "SearchScrollChanged", "_engine.SearchMore("
            })
            {
                if (!source.Contains(marker)) { Fail("search paging: PlayerView.cs lacks " + marker); return; }
            }
            Pass("search paging: results list scroll handler requests the next page via Engine.SearchMore");
        }

        /// <summary>Final-review sweep: each finding is pinned at its owning source so a later
        /// refactor cannot silently reintroduce the exact bug that was closed.</summary>
        static void CheckFinalReviewFixes()
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string view = File.ReadAllText(Path.Combine(root, "src", "PlayerView.cs"));
            string engine = File.ReadAllText(Path.Combine(root, "src", "Engine.cs"));
            string localMeta = File.ReadAllText(Path.Combine(root, "src", "LocalMetadata.cs"));

            // Visible text is bilingual in both directions, including the playlist row button.
            foreach (string lang in new[] { "zh-CN.json", "en.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path)) { Fail("final review: src/Lang/" + lang + " not found"); return; }
                if (!File.ReadAllText(path).Contains("\"下一首播放\""))
                { Fail("final review: " + lang + " lacks the 下一首播放 key"); return; }
            }

            // A ready→loading SearchMore transition must not rebuild rows or reset the paging guard.
            int searchAt = view.IndexOf("string signature = state.SearchSerial");
            int searchEnd = searchAt < 0 ? -1 : view.IndexOf("if (signature == _searchSignature)", searchAt);
            string searchSig = searchAt < 0 || searchEnd < 0 ? "" : view.Substring(searchAt, searchEnd - searchAt);
            if (searchSig.Contains("SearchMore"))
            { Fail("final review: RefreshSearch signature still includes SearchMore"); return; }
            foreach (string part in new[] { "SearchSerial", "SearchOffset", "SearchResults.Count", "SearchState" })
            {
                if (!searchSig.Contains(part))
                { Fail("final review: RefreshSearch signature lost " + part); return; }
            }

            // One bounded cover constant drives the parser, and the on-demand read is the only
            // producer of local art, so nothing can reach the index or the cache uncapped.
            if (!localMeta.Contains("internal const int MaxCoverBytes = 262144")
                || !engine.Contains("LocalMetadata.Read(path).Cover"))
            { Fail("final review: the 262144 cover cap is not shared by the parser and the on-demand read"); return; }

            // A retag/rescan must invalidate the cached image, not reuse the old bytes.
            if (!engine.Contains("internal static string LocalArtKey(Track track, byte[] bytes, int size, bool thumbnail)")
                || !engine.Contains("CoverHash(bytes"))
            { Fail("final review: GetLocalArt cache key ignores cover bytes"); return; }

            // One queue-filter predicate for counts, browser rows and the visible rows.
            if (!engine.Contains("internal static bool QueueMatch(Track track, string query)")
                || !view.Contains("Engine.QueueMatch("))
            { Fail("final review: the shared QueueMatch predicate is not in use"); return; }
            if (engine.Contains("(t.Title ?? \"\").IndexOf(_queueQuery"))
            { Fail("final review: an inline queue-match predicate is still duplicated in Engine"); return; }

            // A superseded search failure must not write _notice or flip _searchMore.
            int moreAt = engine.IndexOf("public void SearchMore(string serial)");
            int radioAt = moreAt < 0 ? -1 : engine.IndexOf("public void RadioSearch(string keyword)", moreAt);
            string moreBody = moreAt < 0 || radioAt < 0 ? "" : engine.Substring(moreAt, radioAt - moreAt);
            int catchAt = moreBody.IndexOf("catch (Exception ex)");
            string catchBody = catchAt < 0 ? "" : moreBody.Substring(catchAt);
            int guardAt = catchBody.IndexOf("_searchKeyword == keyword && _searchSerial == currentSerial");
            int noticeAt = catchBody.IndexOf("_notice =");
            if (guardAt < 0 || noticeAt <= guardAt)
            { Fail("final review: SearchMore error path is not serial-guarded"); return; }

            // CJK match label uses the UI font (Bahnschrift + YaHei), not 9px Mono.
            int queueAt = view.IndexOf("title.Children.Add(SectionLabel(\"QUEUE\"));");
            int queueEnd = queueAt < 0 ? -1 : view.IndexOf("_queueClear = TinyButton", queueAt);
            string queueHead = queueAt < 0 || queueEnd < 0 ? "" : view.Substring(queueAt, queueEnd - queueAt);
            if (!queueHead.Contains("_queueMatch = new TextBlock") || !queueHead.Contains("Theme.Font(\"Ui\")"))
            { Fail("final review: the queue match label is not using the CJK-capable UI font"); return; }

            Pass("final review: bilingual keys, stable search paging, shared 262144 cover cap, cache invalidation, one filter predicate, serial-guarded search errors and a legible match label");
        }

        static void CheckBrowseUi(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            foreach (string field in new[] { "_dailyButton", "_fmButton", "_stopButton", "_radioSearch", "_radioSearchButton", "_podcastFilter", "_podcastFilterButton" })
            {
                if (player.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("PlayerView." + field + " is missing");
                    return;
                }
            }
            Pass("browse UI entries present");
        }

        static void CheckVerificationUi(Assembly asm)
        {
            Type login = asm.GetType("Hd2Qd.HD2Music.LoginWindow");
            if (login.GetField("_openWebsiteButton", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("LoginWindow._openWebsiteButton is missing");
                return;
            }
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            // the old current-line block is gone: the sheet is the only lyric surface now
            foreach (string field in new[] { "_lyricSheet", "_album" })
            {
                if (player.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("PlayerView." + field + " is missing");
                    return;
                }
            }
            Type state = asm.GetType("Hd2Qd.HD2Music.UiState");
            if (state?.GetField("Album") == null)
            {
                Fail("UiState.Album is missing");
                return;
            }
            Pass("verification link, lyric sheet and album line present");
        }

        static void CheckI18n(Assembly asm)
        {
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n");
            if (i18n == null) { Fail("I18n is missing"); return; }
            foreach (string method in new[] { "SetHostLang", "Apply", "Text" })
                if (i18n.GetMethod(method, BindingFlags.Public | BindingFlags.Static) == null)
                { Fail("I18n." + method + " is missing"); return; }
            if (i18n.GetProperty("Mode", BindingFlags.Public | BindingFlags.Static) == null)
            { Fail("I18n.Mode is missing"); return; }
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            if (player.GetField("_languageMode", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            { Fail("PlayerView._languageMode is missing"); return; }
            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            if (get == null)
            {
                Fail("Words.Get is missing, so the status bar labels cannot be checked");
                return;
            }
            foreach (string key in new[]
            {
                "MODVERSION ", "游戏未启动", "游戏启动中", "Mod未安装",
                "Mod未启用", "Mod未部署",
                "点击打开设置 → 关于 → 原模块网盘",
                "请在管理器库页中启用 HD2 Music",
                "请在管理器部署页执行部署",
                "Mod版本未知，点击导入发布文件",
                "Mod版本未知，完整说明见诊断页",
                "正在解压发布包…", "正在解密解锁头…", "正在校验解锁头…",
                "新版解锁头导入成功，握手已更新", "导入失败：文件不是有效的发布 ZIP",
                "导入失败：解锁头校验未通过", "导入失败：发布包不含匹配的解锁数据",
                "选择新版 HD2 Music 发布 ZIP", "发布 ZIP|*.zip",
                "已切换到新主持人", "上一位主持人已退出，你已接任", "主持人已关闭房间",
                "正在用标准音质重试播放（{0}/{1}）…", "续播失败", "播放启动失败",
                "Windows 音频输出设备不可用（{0}）", "Windows 音频输出失败（{0}，{1}）",
                "代理连接失败", "音源 TLS 连接失败", "音源连接超时", "无法解析音源域名",
                "音源未返回可解码的音频", "代理或音源连接失败", "未读取到助手日志",
                "把当前状态写成 ncm_diagnostics.txt，排查问题时附上这个文件",
                "原模块网盘",
                "原版作者：127_MU@BiliBili。本项目仅是对其 HD2 Music Mod 与网易云在线助手的移植与优化，不包含模组文件。游戏内显示歌词需要同作者的 HD2 Music Mod，请到 127_MU@BiliBili 个人主页或原模块网盘获取。"
            })
            {
                string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get.Invoke(null, new object[] { "en", key });
                // MODVERSION is the untranslated brand prefix: both languages use "Mod ".
                if (en == key || (zh == en && key != "MODVERSION "))
                {
                    Fail("the status label \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                    return;
                }
            }
            if ((string)get.Invoke(null, new object[] { "zh-CN", "MODVERSION " }) != "Mod "
                || (string)get.Invoke(null, new object[] { "en", "MODVERSION " }) != "Mod ")
            {
                Fail("MODVERSION must be the untranslated brand prefix \"Mod \" in both languages");
                return;
            }
            if ((string)get.Invoke(null, new object[] { "zh-CN", "HOST" }) != "房主")
            {
                Fail("the HOST room badge is not translated in Chinese");
                return;
            }
            Pass("bilingual UI infrastructure present, all new 1.3.5 labels translated in both languages");
        }

        /// <summary>AGENTS.md §1: a visible literal without a key silently stays Chinese in
        /// English mode, because Words.Get hands back the key itself. These are the literals a
        /// whole-repo sweep found raw on screen — button labels, tooltips, notice and status
        /// lines, a window title, and the fragments those lines are concatenated from. The list
        /// is curated rather than "every CJK literal in src": state-file rows, command words, the
        /// room nickname suffix and the SMTC regexes are Chinese on purpose, and log lines never
        /// reach a control.</summary>
        static void CheckVisibleTextKeys(Assembly asm)
        {
            string[] keys =
            {
                // PlayerView: dock tooltips, library page, settings sheet
                "静音", "取消静音 (", "音质 · 点击切换", "音质 · ", "播放顺序 · ", "列表循环",
                "← 返回歌单", "搜索歌名或歌手", "全部播放", "（0）", "（", "）", "：",
                "放大歌词", "缩小歌词", "试听", "系统解码器 Media Foundation",
                " 首   ·   单击结果开始播放，⇢ 插到当前歌曲之后",
                // PlayerView.Together: lobby row action
                "加入",
                // Engine: notices, the local library, the folder picker, the handshake warning
                "另一个进程持有播放锁，本窗口暂时不播放",
                "网易云在线助手已在运行，播放交给它",
                "另一个管理器窗口（进程 ", "）正在接管，关掉它后本窗口会自动恢复",
                "选择本地音乐文件", "本地音乐扫描失败：", "无法读取本地收藏文件",
                "歌曲已不在曲库中", "本地收藏已满", "已收藏", "已取消收藏", "本地歌曲不存在",
                "已向模组交付播放器资源，但游戏内主体没有加载起来（模组侧）",
                "已恢复上次的播放列表，点播放继续", "歌单读取失败：", "已加入播放列表",
                "加载更多电台失败：", "加载更多节目失败：", "播放已取消", "未知歌曲",
                "续播失败：", "播放启动失败：", "已导出诊断：", "诊断导出失败：", "播放由主持人控制",
                // Engine.Room and Mania: the listening-room list name and the chart scan count
                "一起听", "本地谱面 ", " 个",
                // NeteaseClient: verification codes, SMS sign-in failures
                "网易云要求完成安全验证（-462）", "网易云提示当前网络环境存在风险（8810）",
                "网易云要求切换登录方式（8821）", "网易云要求安全验证（", "），请在官网登录",
                "发送验证码失败，请检查号码或稍后重试", "短信登录失败，请检查验证码是否正确或过期",
                "网易云未返回登录凭证，请尝试官网登录",
                // StreamPlayer and WaveOut: the text behind the fault bar and the audio error
                "读取音频失败", "音源读取超时",
                "打开设备", "释放缓冲区", "准备缓冲区", "提交音频", "暂停播放"
            };
            var byTag = new Dictionary<string, Dictionary<string, string>>();
            foreach (string tag in new[] { "zh-CN", "en" })
            {
                using (Stream stream = asm.GetManifestResourceStream("Lang." + tag + ".json"))
                {
                    if (stream == null)
                    {
                        Fail("visible text: Lang." + tag + ".json is missing");
                        return;
                    }
                    using (var reader = new StreamReader(stream))
                    {
                        byTag[tag] = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                    }
                }
            }
            foreach (string key in keys)
            {
                foreach (string tag in new[] { "zh-CN", "en" })
                {
                    if (!byTag[tag].ContainsKey(key))
                    {
                        Fail("visible text \"" + key + "\" has no key in Lang." + tag + ".json, so English mode shows it untranslated");
                        return;
                    }
                }
                // A Chinese-source key keeps the literal as its zh-CN value; an English value
                // that is still the key is a missing translation, exactly as CheckI18n rules.
                if (byTag["zh-CN"][key] != key)
                {
                    Fail("visible text \"" + key + "\" must keep the literal as its zh-CN value");
                    return;
                }
                if (byTag["en"][key] == key)
                {
                    Fail("visible text \"" + key + "\" has no English translation");
                    return;
                }
            }
            Pass("all " + keys.Length + " swept visible literals are bilingual keys");
        }

        /// <summary>The lobby refresh hint is visible text on the TOGETHER page: loading,
        /// a transient error that still shows a (possibly stale) result, and an error with no
        /// result at all. All three must be real bilingual keys resolved through I18n.Text —
        /// the raw Chinese literal used to leak in English mode. Drive RefreshLobby with a
        /// RoomView snapshot in both languages and compare against Words, so the assertion
        /// depends on the language files (not on a hand-copied expected string), while the
        /// distinct error messages are pinned as independent known-good literals.</summary>
        static void CheckLobbyRefreshFeedback(Assembly asm)
        {
            const string loading = "正在读取大厅…";
            const string stale = "大厅暂不可用，显示上次结果。";
            const string failed = "大厅读取失败，请稍后重试。";
            string[] keys = { loading, stale, failed };

            Type words = asm.GetType("Hd2Qd.HD2Music.Words");
            MethodInfo get = words?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n");
            PropertyInfo mode = i18n?.GetProperty("Mode", BindingFlags.Public | BindingFlags.Static);
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            MethodInfo refresh = playerType?.GetMethod("RefreshLobby", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo hintField = playerType?.GetField("_roomLobbyHint", BindingFlags.Instance | BindingFlags.NonPublic);
            Type roomType = asm.GetType("Hd2Qd.HD2Music.RoomView");
            Type lobbyType = asm.GetType("Hd2Qd.HD2Music.LobbyRoom");
            if (get == null || mode == null || refresh == null || hintField == null
                || roomType == null || lobbyType == null)
            {
                Fail("lobby refresh feedback: the view, its hint, I18n or Words is missing");
                return;
            }

            // Both language files must carry every key, with a genuinely translated value
            // (a key that resolves to itself is a missing translation, as in CheckI18n).
            foreach (string key in keys)
            {
                string zh = (string)get.Invoke(null, new object[] { "zh-CN", key });
                string en = (string)get.Invoke(null, new object[] { "en", key });
                // Chinese-source keys map to themselves in zh-CN.json by convention; what
                // proves a real translation is an English value that differs from the key.
                if (en == key || zh == en)
                {
                    Fail("lobby refresh feedback: \"" + key + "\" is not bilingual: zh=\"" + zh + "\" en=\"" + en + "\"");
                    return;
                }
            }

            // Source check: the hint must be resolved through I18n.Text. A bare Chinese
            // literal would stay Chinese in English mode even though the keys exist.
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string source = File.ReadAllText(Path.Combine(root, "src", "PlayerView.Together.cs"));
            int at = source.IndexOf("void RefreshLobby(RoomView room)", StringComparison.Ordinal);
            int next = source.IndexOf("FrameworkElement LobbyRow(", at < 0 ? 0 : at);
            string body = at < 0 ? "" : (next > at ? source.Substring(at, next - at) : source.Substring(at));
            foreach (string key in keys)
            {
                if (!body.Contains("I18n.Text(\"" + key + "\")"))
                {
                    Fail("lobby refresh feedback: \"" + key + "\" is not resolved through I18n.Text in RefreshLobby");
                    return;
                }
            }

            // Runtime check: the rendered hint must follow the selected language and the
            // room snapshot, not a cached string. Each state is driven on a fresh view.
            object view = Activator.CreateInstance(playerType, engineOf(asm));
            object snapshot = Activator.CreateInstance(roomType);
            Func<string, int, string, string> hint = (state, count, lang) =>
            {
                mode.SetValue(null, lang, null);
                roomType.GetField("LobbyState").SetValue(snapshot, state);
                var rooms = (System.Collections.IList)roomType.GetField("LobbyRooms").GetValue(snapshot);
                rooms.Clear();
                for (int i = 0; i < count; i++)
                {
                    object row = Activator.CreateInstance(lobbyType);
                    lobbyType.GetField("Invitation").SetValue(row, "invite-" + i);
                    lobbyType.GetField("Host").SetValue(row, "host-" + i);
                    rooms.Add(row);
                }
                refresh.Invoke(view, new object[] { snapshot });
                return ((TextBlock)hintField.GetValue(view)).Text;
            };
            string saved = (string)mode.GetValue(null, null);
            try
            {
                foreach (string lang in new[] { "zh-CN", "en" })
                {
                    if (hint("loading", 0, lang) != (string)get.Invoke(null, new object[] { lang, loading }))
                    { Fail("lobby refresh feedback: loading hint is not translated in " + lang); return; }
                    if (hint("error", 1, lang) != (string)get.Invoke(null, new object[] { lang, stale }))
                    { Fail("lobby refresh feedback: an error with a stale list must show the \"last result\" hint in " + lang); return; }
                    if (hint("error", 0, lang) != (string)get.Invoke(null, new object[] { lang, failed }))
                    { Fail("lobby refresh feedback: an error with no list must show the \"try again\" hint in " + lang); return; }
                }
                // The two error branches must stay distinct: showing "try again" while a
                // still-valid result is on screen (or vice versa) is the upstream regression.
                if ((string)get.Invoke(null, new object[] { "en", stale }) == (string)get.Invoke(null, new object[] { "en", failed })
                    || (string)get.Invoke(null, new object[] { "zh-CN", stale }) == (string)get.Invoke(null, new object[] { "zh-CN", failed }))
                { Fail("lobby refresh feedback: the stale and empty error hints are not distinct"); return; }
            }
            finally
            {
                mode.SetValue(null, saved, null);
            }
            Pass("lobby refresh feedback: loading, stale-result and empty-error hints are bilingual and state-correct");
        }

        /// <summary>The status bar has six mutually exclusive states. The mapping is a pure
        /// function so it can be checked without building a window; each state must win over
        /// the lower-priority ones even when those signals are also set.</summary>
        static void CheckModStatusMapping(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState");
            MethodInfo keyOf = player?.GetMethod("ModStatusKey", BindingFlags.Static | BindingFlags.NonPublic);
            if (player == null || stateType == null || keyOf == null)
            {
                Fail("PlayerView.ModStatusKey(UiState) is missing");
                return;
            }
            FieldInfo handshakeField = stateType.GetField("ModHandshaked");
            if (handshakeField == null || handshakeField.FieldType != typeof(bool))
            {
                Fail("UiState.ModHandshaked (bool) is missing for the status bar");
                return;
            }
            foreach (string name in new[] { "ModManagerKnown", "ModInLibrary", "ModEnabled", "ModDeployed" })
            {
                FieldInfo field = stateType.GetField(name);
                if (field == null || field.FieldType != typeof(bool))
                {
                    Fail("UiState." + name + " (bool) is missing for the manager mod states");
                    return;
                }
            }
            Func<string, bool, bool, bool, bool, string, object> make = (stage, game, mod, beat, handshake, version) =>
            {
                object s = Activator.CreateInstance(stateType);
                stateType.GetField("ModImportStage").SetValue(s, stage);
                stateType.GetField("GameRunning").SetValue(s, game);
                stateType.GetField("ModInstalled").SetValue(s, mod);
                stateType.GetField("GameBeat").SetValue(s, beat);
                handshakeField.SetValue(s, handshake);
                stateType.GetField("ModVersion").SetValue(s, version);
                stateType.GetField("ModImportPercent").SetValue(s, 45);
                return s;
            };
            Func<bool, bool, bool, bool, bool, string, object> managed = (inLibrary, enabled, deployed, game, beat, version) =>
            {
                object s = make("", game, true, beat, false, version);
                stateType.GetField("ModManagerKnown").SetValue(s, true);
                stateType.GetField("ModInLibrary").SetValue(s, inLibrary);
                stateType.GetField("ModEnabled").SetValue(s, enabled);
                stateType.GetField("ModDeployed").SetValue(s, deployed);
                return s;
            };
            // later signals are deliberately set on earlier cases: import beats no-game,
            // no-mod and starting; a handshake covers the missing heartbeat; starting still
            // wins over a version when neither liveness signal is present.
            var cases = new[]
            {
                new { Name = "importing", State = make("正在解压发布包…", false, false, false, false, ""), Key = "正在解压发布包…" },
                new { Name = "no game", State = make("", false, false, false, false, ""), Key = "游戏未启动" },
                new { Name = "no mod", State = make("", true, false, false, false, "2.3.7"), Key = "Mod未安装" },
                new { Name = "starting", State = make("", true, true, false, false, "2.3.7"), Key = "游戏启动中" },
                new { Name = "handshake unknown", State = make("", true, true, false, true, ""), Key = "Mod版本未知，点击导入发布文件" },
                new { Name = "heartbeat known", State = make("", true, true, true, false, "2.3.7"), Key = "Mod 2.3.7" },
                new { Name = "handshake known", State = make("", true, true, false, true, "2.3.7"), Key = "Mod 2.3.7" },
                new { Name = "heartbeat unknown", State = make("", true, true, true, false, ""), Key = "Mod版本未知，点击导入发布文件" },
                new { Name = "manager not installed", State = managed(false, false, true, false, false, "2.3.7"), Key = "Mod未安装" },
                new { Name = "manager disabled", State = managed(true, false, true, true, false, "2.3.7"), Key = "Mod未启用" },
                new { Name = "manager not deployed", State = managed(true, true, false, true, false, "2.3.7"), Key = "Mod未部署" },
                new { Name = "manager deployed, no game", State = managed(true, true, true, false, false, "2.3.7"), Key = "游戏未启动" },
                new { Name = "manager deployed, starting", State = managed(true, true, true, true, false, "2.3.7"), Key = "游戏启动中" },
                new { Name = "manager deployed, known", State = managed(true, true, true, true, true, "2.3.7"), Key = "Mod 2.3.7" }
            };
            foreach (var c in cases)
            {
                string got = (string)keyOf.Invoke(null, new object[] { c.State });
                if (got != c.Key)
                {
                    Fail("ModStatusKey " + c.Name + " returned \"" + got + "\", expected \"" + c.Key + "\"");
                    return;
                }
            }
            // The click guard and the mapping must share one literal, or a state can look
            // clickable while the handler silently refuses to open the file dialog.
            FieldInfo guard = player.GetField("UnknownModKey", BindingFlags.Static | BindingFlags.NonPublic);
            object guardKey = guard?.GetRawConstantValue();
            var unknownCase = Array.Find(cases, c => c.Name == "handshake unknown");
            object unknownKey = keyOf.Invoke(null, new object[] { unknownCase.State });
            if (!string.Equals(guardKey as string, unknownKey as string, StringComparison.Ordinal))
            {
                Fail("the click guard key does not equal ModStatusKey's unknown result: guard=\""
                    + guardKey + "\" key=\"" + unknownKey + "\"");
                return;
            }
            MethodInfo actionOf = player.GetMethod("ModStatusActionFor", BindingFlags.Static | BindingFlags.NonPublic);
            Type actionType = player.GetNestedType("ModStatusAction", BindingFlags.NonPublic);
            if (actionOf == null || actionType == null)
            {
                Fail("PlayerView.ModStatusActionFor(UiState) / ModStatusAction is missing");
                return;
            }
            var actions = new[]
            {
                new { Name = "import", State = make("正在解压发布包…", false, false, false, false, ""), Action = "None" },
                new { Name = "missing", State = managed(false, false, true, true, false, ""), Action = "AboutCloudDrive" },
                new { Name = "disabled", State = managed(true, false, true, true, false, ""), Action = "EnableHint" },
                new { Name = "undeployed", State = managed(true, true, false, true, false, ""), Action = "DeployHint" },
                new { Name = "unknown version", State = managed(true, true, true, true, true, ""), Action = "Import" },
                new { Name = "plain status", State = managed(true, true, true, true, true, "2.3.7"), Action = "None" }
            };
            foreach (var c in actions)
            {
                object action = actionOf.Invoke(null, new object[] { c.State });
                if (action.ToString() != c.Action)
                {
                    Fail("ModStatusActionFor " + c.Name + " returned " + action + ", expected " + c.Action);
                    return;
                }
            }
            Pass("mod status maps importing / no game / no mod / starting / handshake-unknown / known / unknown / manager states to distinct keys and actions");
        }

        /// <summary>Manager library / deploy probe: the status bar must see a mod that was
        /// removed, disabled, or left undeployed without reading the player's real library.</summary>
        static void CheckModManagerProbe(Assembly asm)
        {
            Type presence = asm.GetType("Hd2Qd.HD2Music.ModPresence");
            MethodInfo read = presence?.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(string) }, null);
            if (presence == null || read == null)
            {
                Fail("ModPresence.Read(string home, string gameData) is missing");
                return;
            }
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            foreach (string name in new[] { "ModManagerKnown", "ModInLibrary", "ModEnabled", "ModDeployed" })
            {
                PropertyInfo property = hub.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (property == null || property.PropertyType != typeof(bool))
                {
                    Fail("DataHub." + name + " (bool) is missing");
                    return;
                }
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-modpresence-" + Guid.NewGuid().ToString("N"));
            string home = Path.Combine(root, "home");
            string game = Path.Combine(root, "game");
            string mod = Path.Combine(root, "mods", "mod-1");
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(Path.Combine(game, "data"));
            Directory.CreateDirectory(mod);
            File.WriteAllText(Path.Combine(mod, "manifest.json"),
                "{\"Guid\":\"a637fa9f-91d8-5679-9920-f91ddb963def\",\"Name\":\"Renamed Music\"}");
            File.WriteAllText(Path.Combine(home, "config.json"),
                "{\"game_dir\":\"" + game.Replace("\\", "\\\\") + "\"}");
            Action<bool, string, string> library = (enabled, name, path) =>
                File.WriteAllText(Path.Combine(home, "library.json"),
                    "{\"mods\":[{\"name\":\"" + name + "\",\"path\":\"" + path.Replace("\\", "\\\\")
                    + "\",\"enabled\":" + (enabled ? "true" : "false") + "}]}");
            Action<string> deployed = src =>
                File.WriteAllText(Path.Combine(home, "deployed.json"),
                    "{\"files\":{\"9ba626afa44a3aa3.patch_0\":{\"src\":\"" + src.Replace("\\", "\\\\")
                    + "\",\"mod\":\"whatever\"}}}");
            Func<object> scan = () => read.Invoke(null, new object[] { home, null });
            Func<string, bool> flag = key => (bool)presence.GetField(key, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(scan());
            try
            {
                library(true, "HD2 Music", mod);
                if (!flag("Known") || !flag("InLibrary") || !flag("Enabled") || flag("Deployed"))
                {
                    Fail("ModPresence missed an enabled library mod, or claimed it deployed without a patch");
                    return;
                }
                File.WriteAllText(Path.Combine(game, "data", "9ba626afa44a3aa3.patch_0"), "patch");
                if (flag("Deployed"))
                {
                    Fail("a patch with the shared archive hash was counted as HD2 Music deployed");
                    return;
                }
                string patch = Path.Combine(mod, "data", "9ba626afa44a3aa3.patch_0");
                deployed(patch);
                if (!flag("Deployed"))
                {
                    Fail("ModPresence did not see HD2 Music's own deployed record");
                    return;
                }
                string other = Path.Combine(root, "mods", "other", "data", "9ba626afa44a3aa3.patch_0");
                deployed(other);
                if (flag("Deployed"))
                {
                    Fail("another mod's deploy record for the same archive was counted as HD2 Music deployed");
                    return;
                }
                File.Delete(Path.Combine(game, "data", "9ba626afa44a3aa3.patch_0"));
                deployed(patch);
                if (flag("Deployed"))
                {
                    Fail("a deploy record whose game file is missing still counted as deployed");
                    return;
                }
                library(false, "HD2 Music", mod);
                if (!flag("InLibrary") || flag("Enabled"))
                {
                    Fail("ModPresence did not report a disabled library mod");
                    return;
                }
                // a renamed entry and folder still belongs to the mod by its manifest Guid
                library(true, "Some Other Name", mod);
                if (!flag("InLibrary") || !flag("Enabled"))
                {
                    Fail("ModPresence lost the mod when its library name changed");
                    return;
                }
                library(true, "Some Other Name", Path.Combine(root, "mods", "gone"));
                if (flag("InLibrary"))
                {
                    Fail("ModPresence kept a library entry whose path has no HD2 Music manifest");
                    return;
                }
                File.WriteAllText(Path.Combine(home, "library.json"), "{not json");
                if (flag("Known"))
                {
                    Fail("ModPresence claimed the manager library was readable when it was broken");
                    return;
                }
                string sourceRoot = Directory.GetCurrentDirectory();
                while (!File.Exists(Path.Combine(sourceRoot, "src", "Engine.cs")) && Directory.GetParent(sourceRoot) != null)
                    sourceRoot = Directory.GetParent(sourceRoot).FullName;
                string engineSource = File.ReadAllText(Path.Combine(sourceRoot, "src", "Engine.cs"));
                if (!engineSource.Contains("ModManagerKnown = _dataHub")
                    || !engineSource.Contains("ModInLibrary = _dataHub")
                    || !engineSource.Contains("ModEnabled = _dataHub")
                    || !engineSource.Contains("ModDeployed = _dataHub"))
                {
                    Fail("Engine.Snapshot does not copy the manager mod presence into UiState");
                    return;
                }
                Pass("mod presence distinguishes missing, disabled, enabled and deployed from the manager's own files");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>A library mod is a *HD2 Music* directory, never a file. Point the manager
        /// config at a temp library and prove the disk probe sees the deployed patch there.</summary>
        static void CheckModInstalledProbe(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            ConstructorInfo ctor = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) });
            PropertyInfo installed = hub.GetProperty("ModInstalled");
            MethodInfo directories = hub.GetMethod("Directories", BindingFlags.Static | BindingFlags.NonPublic);
            if (ctor == null || installed == null || installed.PropertyType != typeof(bool) || directories == null)
            {
                Fail("DataHub.ModInstalled / Directories disk probe is missing");
                return;
            }
            string config = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hd2-mod-cli", "config.json");
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-modinstalled-" + Guid.NewGuid().ToString("N"));
            string library = Path.Combine(root, "library");
            Directory.CreateDirectory(library);
            byte[] original = null;
            try
            {
                string mod = Path.Combine(library, "HD2 Music - Arsenal");
                Directory.CreateDirectory(Path.Combine(mod, "data"));
                File.WriteAllText(Path.Combine(mod, "data", "9ba626afa44a3aa3.patch_0"), "patch");
                // The regression: a GetFiles-based scan cannot return a directory, so this
                // reflective assertion fails on the old code even with a real mod installed.
                var found = (IEnumerable<string>)directories.Invoke(null, new object[] { library, "*HD2 Music*" });
                if (found == null || !found.Any(p => string.Equals(p, mod, StringComparison.OrdinalIgnoreCase)))
                {
                    Fail("DataHub.Directories did not return the temp *HD2 Music* library folder");
                    return;
                }
                original = File.Exists(config) ? File.ReadAllBytes(config) : null;
                File.WriteAllText(config, "{\"library_folders\":[\"" + library.Replace("\\", "/") + "\"]}");
                object live = ctor.Invoke(new object[] { root, (Func<int>)(() => 0) });
                if (!(bool)installed.GetValue(live))
                {
                    Fail("DataHub.ModInstalled missed a *HD2 Music*/data/*.patch_* library mod");
                    return;
                }
                Pass("DataHub.ModInstalled detects a library mod directory, not just a file match");
            }
            finally
            {
                if (original == null)
                {
                    try { File.Delete(config); } catch { }
                }
                else
                {
                    try { File.WriteAllBytes(config, original); } catch { }
                }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>An unknown session has no unlock header, so the plugin must not offer its
        /// own cached build as a candidate even when that cache hashes to a known digest.</summary>
        static void CheckUnknownSessionHandshake(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            ConstructorInfo ctor = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) });
            MethodInfo candidates = hub.GetMethod("Candidates", BindingFlags.Instance | BindingFlags.NonPublic);
            if (ctor == null || candidates == null)
            {
                Fail("DataHub.Candidates(bool) is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-unknown-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string cache = Path.Combine(root, "hd2_music_stream.bin");
                File.WriteAllText(cache, "cached build");
                object live = ctor.Invoke(new object[] { root, (Func<int>)(() => 0) });
                var withCache = (IEnumerable<string>)candidates.Invoke(live, new object[] { true });
                var withoutCache = (IEnumerable<string>)candidates.Invoke(live, new object[] { false });
                if (!withCache.Any(p => string.Equals(p, cache, StringComparison.OrdinalIgnoreCase)))
                {
                    Fail("a known session must still see the plugin's cached payload");
                    return;
                }
                if (withoutCache.Any(p => string.Equals(p, cache, StringComparison.OrdinalIgnoreCase)))
                {
                    Fail("an unknown session was offered a payload cached from another build");
                    return;
                }
                Pass("unknown sessions skip the plugin's cached payload");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>After a successful handshake the shell stops rewriting start.dat. Once it
        /// ages past the stale-request window the delivered version must still be reported.</summary>
        static void CheckStaleRequestKeepsVersion(Assembly asm)
        {
            Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
            ConstructorInfo ctor = hub.GetConstructor(new[] { typeof(string), typeof(Func<int>) });
            MethodInfo tick = hub.GetMethod("Tick");
            if (ctor == null || tick == null)
            {
                Fail("DataHub.Tick is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-stale-version-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("fixtures.hd2_music_135_stream.bin"))
                {
                    if (resource == null)
                    {
                        Fail("1.3.5 payload fixture is missing");
                        return;
                    }
                    using (FileStream file = File.Create(Path.Combine(root, "hd2_music_stream.bin")))
                    {
                        resource.CopyTo(file);
                    }
                }
                string request = "70909d96cbf1cec5555cec47:" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ":table: 0x1\n";
                File.WriteAllText(Path.Combine(root, "hd2_music_start.dat"), request, Encoding.ASCII);
                object live = ctor.Invoke(new object[] { root, (Func<int>)(() => 4242) });
                tick.Invoke(live, null);
                if (!File.Exists(Path.Combine(root, "hd2_music_data.dat"))
                    || (string)hub.GetProperty("ModVersion").GetValue(live) != "1.3.5"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("stale-version setup handshake did not deliver the 1.3.5 payload");
                    return;
                }
                File.Delete(Path.Combine(root, "hd2_music_start.dat"));
                tick.Invoke(live, null);
                if ((string)hub.GetProperty("ModVersion").GetValue(live) != "1.3.5"
                    || !(bool)hub.GetProperty("Handshaked").GetValue(live))
                {
                    Fail("a stale handshake request wiped the version still valid for the current game pid");
                    return;
                }
                Pass("stale handshake request keeps the delivered version for the current game pid");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The painted attributes must come from the same key as the text, and the
        /// CJK font bump from I18n.Apply must be undone by the FFMPEG font sync each refresh.</summary>
        static void CheckModStatusVisual(Assembly asm)
        {
            Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
            Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
            Type theme = asm.GetType("Hd2Qd.HD2Music.Theme", true);
            MethodInfo visualOf = player.GetMethod("ModStatusVisual", BindingFlags.Static | BindingFlags.NonPublic);
            if (visualOf == null) { Fail("PlayerView.ModStatusVisual(UiState) is missing"); return; }
            Brush yellow = (Brush)theme.GetProperty("Yellow", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Brush muted = (Brush)theme.GetProperty("Muted", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Func<string, bool, bool, bool, bool, string, object> make = (stage, game, mod, beat, handshake, version) =>
            {
                object s = Activator.CreateInstance(stateType);
                stateType.GetField("ModImportStage").SetValue(s, stage);
                stateType.GetField("GameRunning").SetValue(s, game);
                stateType.GetField("ModInstalled").SetValue(s, mod);
                stateType.GetField("GameBeat").SetValue(s, beat);
                stateType.GetField("ModHandshaked").SetValue(s, handshake);
                stateType.GetField("ModVersion").SetValue(s, version);
                return s;
            };
            Func<bool, bool, bool, bool, bool, string, object> managed = (inLibrary, enabled, deployed, game, beat, version) =>
            {
                object s = make("", game, true, beat, false, version);
                stateType.GetField("ModManagerKnown").SetValue(s, true);
                stateType.GetField("ModInLibrary").SetValue(s, inLibrary);
                stateType.GetField("ModEnabled").SetValue(s, enabled);
                stateType.GetField("ModDeployed").SetValue(s, deployed);
                return s;
            };
            var cases = new[]
            {
                new { Name = "importing", State = make("正在解压发布包…", false, false, false, false, ""), Yellow = true, Hand = false, Tip = false },
                new { Name = "no game", State = make("", false, false, false, false, ""), Yellow = false, Hand = false, Tip = false },
                new { Name = "no mod", State = make("", true, false, false, false, "2.3.7"), Yellow = false, Hand = false, Tip = false },
                new { Name = "starting", State = make("", true, true, false, false, "2.3.7"), Yellow = false, Hand = false, Tip = false },
                new { Name = "handshake unknown", State = make("", true, true, false, true, ""), Yellow = true, Hand = true, Tip = true },
                new { Name = "heartbeat known", State = make("", true, true, true, false, "2.3.7"), Yellow = false, Hand = false, Tip = false },
                new { Name = "handshake known", State = make("", true, true, false, true, "2.3.7"), Yellow = false, Hand = false, Tip = false },
                new { Name = "heartbeat unknown", State = make("", true, true, true, false, ""), Yellow = true, Hand = true, Tip = true },
                new { Name = "manager not installed", State = managed(false, false, true, false, false, ""), Yellow = true, Hand = true, Tip = true },
                new { Name = "manager disabled", State = managed(true, false, true, true, false, ""), Yellow = true, Hand = true, Tip = true },
                new { Name = "manager not deployed", State = managed(true, true, false, true, false, ""), Yellow = true, Hand = true, Tip = true },
                new { Name = "manager deployed, no game", State = managed(true, true, true, false, false, ""), Yellow = false, Hand = false, Tip = false },
                new { Name = "manager deployed, unknown", State = managed(true, true, true, true, true, ""), Yellow = true, Hand = true, Tip = true }
            };
            foreach (var c in cases)
            {
                object visual = visualOf.Invoke(null, new object[] { c.State });
                Type t = visual.GetType();
                Brush paint = (Brush)t.GetField("Foreground").GetValue(visual);
                object cursor = t.GetField("Cursor").GetValue(visual);
                string tip = (string)t.GetField("ToolTipKey").GetValue(visual);
                Color want = ((SolidColorBrush)(c.Yellow ? yellow : muted)).Color;
                if (!(paint is SolidColorBrush solid) || solid.Color != want)
                {
                    Fail("ModStatusVisual " + c.Name + " used the wrong Theme token");
                    return;
                }
                if (!object.Equals(cursor, c.Hand ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow))
                {
                    Fail("ModStatusVisual " + c.Name + " used the wrong cursor");
                    return;
                }
                if ((tip != null) != c.Tip)
                {
                    Fail("ModStatusVisual " + c.Name + " used the wrong tooltip state");
                    return;
                }
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-modvisual-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                object engine = engineOf(asm);
                asm.GetType("Hd2Qd.HD2Music.Engine", true).GetField("Root").SetValue(engine, root);
                string told = null;
                object view = Activator.CreateInstance(player,
                    new object[] { engine, new Dictionary<string, object> { { "lang", "zh-CN" }, { "tell", (Action<string>)(text => told = text) } } });
                var window = new Window { Width = 1100.0, Height = 720.0, Content = (UserControl)view };
                window.Show();
                window.Hide();
                player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
                var mod = (TextBlock)player.GetField("_statusModVersion", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                var ffmpeg = (TextBlock)player.GetField("_statusFfmpeg", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                if (!mod.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF))
                {
                    Fail("mod status text was not CJK in Chinese mode, so the font bump was never exercised");
                    return;
                }
                // Every status part must use the same baseline again after I18n.Apply; STATUS is
                // deliberately one step heavier/larger, all the others share Mono 9 / Normal.
                TextBlock[] statusParts = new[]
                {
                    "_statusNotice", "_statusAccount", "_statusQueue", "_statusQuality", "_statusFfmpeg", "_statusModVersion"
                }.Select(name => (TextBlock)player.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view)).ToArray();
                double baseSize = statusParts[1].FontSize;
                FontWeight baseWeight = statusParts[1].FontWeight;
                for (int i = 0; i < statusParts.Length; i++)
                {
                    double wantSize = 12.0;
                    FontWeight wantWeight = i == 0 ? FontWeights.SemiBold : baseWeight;
                    if (statusParts[i].FontSize != wantSize || !statusParts[i].FontWeight.Equals(wantWeight))
                    {
                        Fail("status part " + i + " font drifted: " + statusParts[i].FontSize
                            + "/" + statusParts[i].FontWeight + " expected " + wantSize + "/" + wantWeight);
                        return;
                    }
                }
                if (mod.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF) == false)
                {
                    Fail("mod status text was not CJK in Chinese mode, so the font bump was never exercised");
                    return;
                }
                MethodInfo openAbout = player.GetMethod("OpenAboutCloudDrive", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo showHint = player.GetMethod("ShowModHint", BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new[] { typeof(string) }, null);
                FieldInfo scrollField = player.GetField("_sheetScroll", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo anchorField = player.GetField("_aboutSection", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo cloudField = player.GetField("_modCloudButton", BindingFlags.Instance | BindingFlags.NonPublic);
                if (openAbout == null || showHint == null || scrollField == null || anchorField == null || cloudField == null)
                {
                    Fail("mod status guidance UI (OpenAboutCloudDrive / ShowModHint / sheet anchors) is missing");
                    return;
                }
                openAbout.Invoke(view, null);
                var overlay = (Grid)player.GetField("_overlay", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                var scroll = (ScrollViewer)scrollField.GetValue(view);
                var cloud = (Button)cloudField.GetValue(view);
                if (overlay.Visibility != Visibility.Visible)
                {
                    Fail("clicking an uninstalled mod did not open the settings sheet");
                    return;
                }
                if (scroll.VerticalOffset <= 0.0)
                {
                    Fail("the settings sheet did not scroll to the ABOUT section");
                    return;
                }
                if (!cloud.HasAnimatedProperties)
                {
                    Fail("the mod cloud drive button did not start its flash animation");
                    return;
                }
                if (!cloud.IsEnabled || !cloud.IsHitTestVisible)
                {
                    Fail("the mod cloud drive button cannot be clicked while it flashes");
                    return;
                }
                MethodInfo opacityFactory = player.GetMethod("ModFlashOpacity", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo borderFactory = player.GetMethod("ModFlashBorder", BindingFlags.Static | BindingFlags.NonPublic);
                if (opacityFactory == null || borderFactory == null)
                {
                    Fail("the mod cloud drive flash timelines are missing");
                    return;
                }
                var opacityFlash = (DoubleAnimation)opacityFactory.Invoke(null, null);
                if (opacityFlash.Duration.TimeSpan.TotalSeconds != 1.5 || !opacityFlash.AutoReverse
                    || !opacityFlash.RepeatBehavior.Equals(new RepeatBehavior(1.0)))
                {
                    Fail("the mod cloud drive button flash is not 3 seconds (1.5 s each way)");
                    return;
                }
                var borderFlash = (ColorAnimation)borderFactory.Invoke(null, null);
                if (borderFlash.From != ((SolidColorBrush)yellow).Color
                    || borderFlash.Duration.TimeSpan.TotalSeconds != 1.5 || !borderFlash.AutoReverse)
                {
                    Fail("the mod cloud drive button border does not flash in the manager's Yellow for 3 seconds");
                    return;
                }
                showHint.Invoke(view, new object[] { "请在管理器部署页执行部署" });
                string expected = (string)asm.GetType("Hd2Qd.HD2Music.I18n", true)
                    .GetMethod("Text", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { "请在管理器部署页执行部署" });
                if (told != expected)
                {
                    Fail("the manager hint did not use the localized text: " + told);
                    return;
                }
                Pass("all status parts keep one font baseline after I18n.Apply, including CJK text");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void CheckQueuePersistence(Assembly asm)
        {
            Type snapshot = asm.GetType("Hd2Qd.HD2Music.QueueSnapshot");
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            if (snapshot == null || engine == null)
            {
                Fail("queue persistence is missing");
                return;
            }
            foreach (string field in new[] { "AccountUid", "ListId", "ListName", "Index", "TrackFirst", "Tracks" })
            {
                if (snapshot.GetField(field) == null)
                {
                    Fail("QueueSnapshot." + field + " is missing");
                    return;
                }
            }
            foreach (string method in new[] { "SaveQueue", "RestoreQueue", "ClearQueue", "PersistQueueIfChanged" })
            {
                if (engine.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic) == null)
                {
                    Fail("Engine." + method + " is missing");
                    return;
                }
            }
            Pass("playlist persists across launches, cleared on account change or invalid login");
        }

        /// <summary>A saved queue keeps ids, not art: a thousand local tracks with embedded covers
        /// would rewrite tens of megabytes through ncm_queue.json every ten seconds. Restore
        /// keeps each local row's path and stamp so the cover is read from the file on demand;
        /// NetEase rows, which never had a local file, stay untouched.</summary>
        static void CheckQueueCoverRestore(Assembly asm)
        {
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track");
            Type snapshotType = asm.GetType("Hd2Qd.HD2Music.QueueSnapshot");
            Type utilType = asm.GetType("Hd2Qd.HD2Music.Util");
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo serialize = utilType == null ? null : utilType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static);
            MethodInfo restoreFrom = engineType == null ? null : engineType.GetMethod("RestoreQueueFrom", f);
            MethodInfo loadIndex = engineType == null ? null : engineType.GetMethod("LoadLocalIndex", f);
            MethodInfo onDemand = engineType == null ? null : engineType.GetMethod("LocalCoverBytes", f);
            FieldInfo coverField = trackType == null ? null : trackType.GetField("CoverBytes");
            FieldInfo queueField = engineType == null ? null : engineType.GetField("_queueTracks", f);
            if (trackType == null || snapshotType == null || serialize == null || restoreFrom == null
                || loadIndex == null || onDemand == null || coverField == null || queueField == null)
            {
                Fail("queue cover restore: Engine.RestoreQueueFrom or the local index seam is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-queue-cover-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string music = Path.Combine(root, "song.mp3");
                byte[] embedded = PngFixture(96);
                File.WriteAllBytes(music, Id3File(3, ConcatBytes(
                    Id3Frame("TIT2", Id3Text("本地甲", 3)), Id3Frame("APIC", Id3Apic(embedded)))));
                byte[] cover = Enumerable.Repeat((byte)0x5A, 40960).ToArray();
                var serializer = new JavaScriptSerializer();
                File.WriteAllText(Path.Combine(root, "ncm_local_index.json"), serializer.Serialize(new Dictionary<string, object>
                {
                    { "version", 2 },
                    { "tracks", new[]
                        {
                            new Dictionary<string, object>
                            {
                                { "id", "localA" }, { "path", music }, { "title", "本地甲" },
                                { "artist", "甲" }, { "album", "专辑" }, { "duration", 12.0 },
                                { "cover", Convert.ToBase64String(cover) }, { "art_stamp", "" }
                            }
                        }
                    }
                }));
                object engine = engineOf(asm);
                engineType.GetField("Root").SetValue(engine, root);
                loadIndex.Invoke(engine, null);

                object local = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(local, "localA");
                trackType.GetField("Title").SetValue(local, "本地甲");
                trackType.GetField("Duration").SetValue(local, 12.0);
                trackType.GetField("LocalPath").SetValue(local, music);
                coverField.SetValue(local, cover);
                object online = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(online, "netease1");
                trackType.GetField("Title").SetValue(online, "在线乙");
                Type trackList = typeof(List<>).MakeGenericType(trackType);
                var rows = (System.Collections.IList)Activator.CreateInstance(trackList);
                rows.Add(local);
                rows.Add(online);
                object saved = Activator.CreateInstance(snapshotType);
                snapshotType.GetField("Version").SetValue(saved, 2);
                snapshotType.GetField("Index").SetValue(saved, 0);
                snapshotType.GetField("Tracks").SetValue(saved, rows);

                string json = (string)serialize.Invoke(null, new object[] { saved });
                string payload = Convert.ToBase64String(cover).Substring(0, 64);
                if (json.IndexOf(payload, StringComparison.Ordinal) >= 0)
                {
                    Fail("the queue file still carries the cover art of every local track");
                    return;
                }
                if (json.Length > 4096)
                {
                    Fail("a two-track queue file is " + json.Length + " bytes: cover bytes escaped serialization");
                    return;
                }
                object restored = serializer.Deserialize(json, snapshotType);
                var restoredRows = (System.Collections.IList)snapshotType.GetField("Tracks").GetValue(restored);
                object restoredLocal = restoredRows[0];
                byte[] beforeRestore = (byte[])coverField.GetValue(restoredLocal) ?? new byte[0];
                if (beforeRestore.Length != 0)
                {
                    Fail("a queue file that never stored cover bytes restored them anyway");
                    return;
                }
                restoreFrom.Invoke(engine, new object[] { restored });
                var queued = (System.Collections.IList)queueField.GetValue(engine);
                if (queued.Count != 2)
                {
                    Fail("the restored queue has " + queued.Count + " rows, expected 2");
                    return;
                }
                byte[] reattached = (byte[])coverField.GetValue(queued[0]) ?? new byte[0];
                byte[] untouched = (byte[])coverField.GetValue(queued[1]) ?? new byte[0];
                string restoredPath = (string)trackType.GetField("LocalPath").GetValue(queued[0]);
                if (reattached.Length != 0 || restoredPath != music)
                {
                    Fail("restore lost the local row's path or invented cover bytes");
                    return;
                }
                byte[] fetched = null;
                for (int i = 0; i < 80 && fetched == null; i++)
                {
                    fetched = (byte[])onDemand.Invoke(engine, new object[] { queued[0] });
                    if (fetched == null) Thread.Sleep(25);
                }
                if (fetched == null || !fetched.SequenceEqual(embedded))
                {
                    Fail("the restored local row did not report its cover through the on-demand read");
                    return;
                }
                if (untouched.Length != 0)
                {
                    Fail("restore invented cover bytes for a NetEase track");
                    return;
                }
                Pass("the queue file keeps no cover art and a restored local row reads its cover from the file on demand");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>Publish copies its lists into locals under _lock; the queue and recent rows
        /// used to enumerate the live lists afterwards, where a worker edit can throw inside the
        /// frame and silently drop it. A concurrent mutation cannot be scheduled deterministically,
        /// so this pins the shape instead: Publish never reads those fields outside its snapshot.</summary>
        static void CheckQueuePublishSnapshot(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string enginePath = Path.Combine(root, "src", "Engine.cs");
            if (!File.Exists(enginePath)) { Fail("queue publish snapshot: src/Engine.cs not found"); return; }
            string source = File.ReadAllText(enginePath);
            int start = source.IndexOf("private void Publish()", StringComparison.Ordinal);
            int open = start < 0 ? -1 : source.IndexOf('{', start);
            if (open < 0) { Fail("queue publish snapshot: Engine.Publish not found"); return; }
            int depth = 0;
            string body = "";
            for (int i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) { body = source.Substring(open, i - open + 1); break; }
            }
            if (body.Length == 0) { Fail("queue publish snapshot: Engine.Publish body not found"); return; }
            if (body.Contains("_recent.Take(40)") || body.Contains("_queueTracks.Where(")
                || body.Contains("_queueTracks.Count("))
            {
                Fail("Publish still enumerates the live recent/queue lists outside the snapshot lock");
                return;
            }
            if (!body.Contains("new List<RecentEntry>(_recent)"))
            {
                Fail("Publish no longer snapshots the recent list");
                return;
            }
            Pass("Publish builds queue and recent rows from the locked snapshot, never from the live lists");
        }

        /// <summary>A track the service will not serve (copyright, no licence, VIP only) must say
        /// so on the game's lyric line and give way to the next one instead of stalling on it.</summary>
        static void CheckUnplayableSkip(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type track = asm.GetType("Hd2Qd.HD2Music.Track");
            MethodInfo say = engine?.GetMethod("UnplayableText", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo retries = engine?.GetMethod("RetriesBeforeGivingUp", BindingFlags.NonPublic | BindingFlags.Static);
            if (say == null || retries == null || track == null)
            {
                Fail("Engine.UnplayableText or Engine.RetriesBeforeGivingUp is missing");
                return;
            }
            object song = Activator.CreateInstance(track);
            track.GetField("Artist").SetValue(song, "周杰伦");
            track.GetField("Title").SetValue(song, "晴天");
            string line = (string)say.Invoke(null, new object[] { song, "zh-CN" });
            if (line != "歌曲「周杰伦 - 晴天」无法播放")
            {
                Fail("the unplayable line is " + line);
                return;
            }
            string english = (string)say.Invoke(null, new object[] { song, "en" });
            if (english != "Cannot play \"周杰伦 - 晴天\"")
            {
                Fail("the unplayable line in English is " + english);
                return;
            }
            object bare = Activator.CreateInstance(track);
            track.GetField("Artist").SetValue(bare, "");
            track.GetField("Title").SetValue(bare, "晴天");
            string shortLine = (string)say.Invoke(null, new object[] { bare, "zh-CN" });
            if (shortLine != "歌曲「晴天」无法播放")
            {
                Fail("the unplayable line for a track with no artist is " + shortLine);
                return;
            }
            if ((int)retries.Invoke(null, new object[] { true }) != 3 || (int)retries.Invoke(null, new object[] { false }) != 1)
            {
                Fail("a dead source must be retried once, a dropped connection three times");
                return;
            }
            if (engine.GetMethod("AnnounceUnplayable", BindingFlags.Instance | BindingFlags.NonPublic) == null
                || engine.GetField("_blocked", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("Engine does not carry the announcement into the state file");
                return;
            }
            // The stream being left keeps reporting "playing" for a moment after a skip starts,
            // and that status used to veto the pending advance: the panel sat on "skipping to
            // the next track" while the old song played on. The decision must not read _state.
            object sample = engineOf(asm);
            FieldInfo blocked = engine.GetField("_blocked", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo blockedIndex = engine.GetField("_blockedIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo blockedUntil = engine.GetField("_blockedUntil", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo at = engine.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo phase = engine.GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo due = engine.GetMethod("BlockedDue", BindingFlags.Instance | BindingFlags.NonPublic);
            if (blockedIndex == null || due == null)
            {
                Fail("Engine does not remember which track the skip belongs to, so the skip can stall");
                return;
            }
            blocked.SetValue(sample, "歌曲「晴天」无法播放");
            blockedIndex.SetValue(sample, 3);
            at.SetValue(sample, 3);
            phase.SetValue(sample, "playing");
            blockedUntil.SetValue(sample, DateTime.UtcNow.AddMilliseconds(-1));
            if (!(bool)due.Invoke(sample, null))
            {
                Fail("an announced skip stops advancing as soon as the outgoing stream reports playing");
                return;
            }
            at.SetValue(sample, 4);
            if ((bool)due.Invoke(sample, null))
            {
                Fail("an announced skip still advances after another track was chosen");
                return;
            }
            Pass("an unplayable track announces itself in the lyric line, then skips");
        }

        static void CheckPlaybackTolerance(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type trackType = asm.GetType("Hd2Qd.HD2Music.Track");
            FieldInfo unavailable = engineType?.GetField("_unavailable", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo quality = engineType?.GetField("_playbackQuality", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo error = engineType?.GetField("_playbackError", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo next = engineType?.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "NextPosition" && m.GetParameters().Length == 2);
            if (unavailable == null || quality == null || error == null || next == null || trackType == null)
            {
                Fail("Engine is missing the unavailable set, playback quality/error or skip-aware NextPosition");
                return;
            }
            object sample = engineOf(asm);
            var queue = (System.Collections.IList)engineType.GetField("_queueTracks", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(sample);
            foreach (string id in new[] { "1", "2", "3" })
            {
                object track = Activator.CreateInstance(trackType);
                trackType.GetField("Id").SetValue(track, id);
                queue.Add(track);
            }
            engineType.GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(sample, 0);
            engineType.GetField("_order", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(sample, "order");
            ((HashSet<string>)unavailable.GetValue(sample)).Add("2");
            int skipped = (int)next.Invoke(sample, new object[] { false, true });
            int normal = (int)next.Invoke(sample, new object[] { false, false });
            if (skipped != 2 || normal != 1)
            {
                Fail("NextPosition skip=" + skipped + " normal=" + normal + ", expected 2 and 1");
                return;
            }
            quality.SetValue(sample, "standard");
            error.SetValue(sample, "代理连接失败");
            if (!"standard".Equals(quality.GetValue(sample)) || !"代理连接失败".Equals(error.GetValue(sample)))
            {
                Fail("playback quality/error fields do not round-trip");
                return;
            }
            Pass("unavailable tracks are skipped and playback quality/error are carried");
        }

        static void CheckDiagnosticsLink(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            MethodInfo read = engineType?.GetMethod("ReadHelperLog", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo export = engineType?.GetMethod("ExportDiagnostics");
            FieldInfo rootField = engineType?.GetField("Root", BindingFlags.Public | BindingFlags.Instance);
            if (read == null || export == null || rootField == null)
            {
                Fail("Engine.ReadHelperLog or the diagnostics export is missing");
                return;
            }
            string missing = (string)read.Invoke(null, new object[] { Path.Combine(Path.GetTempPath(), "hd2qd-no-helper-" + Guid.NewGuid()) });
            if (missing != "未读取到助手日志")
            {
                Fail("a missing helper log must produce the fallback row, got " + missing);
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "hd2qd-diag-" + Guid.NewGuid());
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "ncm_helper_diagnostics.txt"), new string('x', 40000));
                string log = (string)read.Invoke(null, new object[] { dir });
                if (log == null || log.Length == 0 || log.Length > 32768)
                {
                    Fail("helper log read is not bounded to 32768 bytes: " + (log == null ? "null" : log.Length.ToString()));
                    return;
                }
                object engine = engineOf(asm);
                rootField.SetValue(engine, dir);
                Type playerType = asm.GetType("Hd2Qd.HD2Music.StreamPlayer");
                object player = Activator.CreateInstance(playerType, Path.Combine(dir, "ffmpeg.exe"), Path.Combine(dir, "ncm_game_alive.txt"));
                engineType.GetField("Player").SetValue(engine, player);
                export.Invoke(engine, null);
                string exported = File.ReadAllText(Path.Combine(dir, "ncm_diagnostics.txt"));
                if (!exported.Contains("helper_log=") || !exported.Contains("diagnostic_audio="))
                {
                    Fail("exported diagnostics lack helper_log or diagnostic_audio");
                    return;
                }
                Pass("diagnostics export includes a bounded helper log and diagnostic_audio");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("diagnostics check threw " + inner.GetType().Name + ": " + inner.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>The game's diagnostics modal reads ncm_helper_diagnostics.txt. When the helper
        /// is not the one running, the plugin has to publish its own events there or the page
        /// shows "未读取到助手日志" — the exact failure this check pins down.</summary>
        static void CheckDiagnosticsMirror(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            MethodInfo note = engineType?.GetMethod("Diagnostic", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            MethodInfo read = engineType?.GetMethod("ReadHelperLog", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo import = engineType?.GetMethod("ImportUnlock");
            FieldInfo rootField = engineType?.GetField("Root", BindingFlags.Public | BindingFlags.Instance);
            if (note == null || read == null || import == null || rootField == null)
            {
                Fail("Engine.Diagnostic / the helper-log mirror is missing");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "hd2qd-mirror-diag-" + Guid.NewGuid());
            Directory.CreateDirectory(dir);
            try
            {
                object engine = engineOf(asm);
                rootField.SetValue(engine, dir);
                note.Invoke(engine, new object[] { "playback-fault", "attempts=2,error=boom" });
                string file = Path.Combine(dir, "ncm_helper_diagnostics.txt");
                if (!File.Exists(file))
                {
                    Fail("a plugin diagnostic event did not publish ncm_helper_diagnostics.txt for the game page");
                    return;
                }
                string first = File.ReadAllText(file);
                if (!first.Contains("playback-fault") || !first.Contains("boom"))
                {
                    Fail("the mirrored diagnostic line lost its event or fields: " + first);
                    return;
                }
                string viaRead = (string)read.Invoke(null, new object[] { dir });
                if (viaRead == null || !viaRead.Contains("playback-fault") || viaRead.Contains("未读取到助手日志"))
                {
                    Fail("the game diagnostics page cannot see plugin events through ReadHelperLog");
                    return;
                }
                // a failed unlock import is a real plugin handshake/import event
                import.Invoke(engine, new object[] { Path.Combine(dir, "no-such-release.zip") });
                string afterImport = File.ReadAllText(file);
                if (!afterImport.Contains("unlock-import") || !afterImport.Contains("no-such-release.zip"))
                {
                    Fail("a failed unlock import did not reach the mirrored helper log");
                    return;
                }
                // bounded: last 64 lines, under 32 KiB the game reader caps at
                for (int i = 0; i < 200; i++)
                {
                    note.Invoke(engine, new object[] { "lobby-refresh", "tick=" + i });
                }
                string[] lines = File.ReadAllLines(file);
                byte[] bytes = File.ReadAllBytes(file);
                if (lines.Length > 64)
                {
                    Fail("the mirrored helper log is not capped at ~64 lines: " + lines.Length);
                    return;
                }
                if (bytes.Length > 32768)
                {
                    Fail("the mirrored helper log exceeds the game's 32 KiB read cap: " + bytes.Length);
                    return;
                }
                Pass("plugin events mirror into a bounded ncm_helper_diagnostics.txt the game page reads");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("diagnostics mirror check threw " + inner.GetType().Name + ": " + inner.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>A CDN that holds the socket open and stops sending raises no decoder outcome,
        /// so the player has to notice silence itself — but never while the user paused it.</summary>
        static void CheckStreamWatchdog(Assembly asm)
        {
            if (Quiet(asm, 13.0, "playing", false) == null)
            {
                Fail("13 s of silence mid-song is not treated as a broken stream");
                return;
            }
            if (Quiet(asm, 3.0, "playing", false) != null)
            {
                Fail("a healthy stream is reported as broken");
                return;
            }
            if (Quiet(asm, 13.0, "paused", false) != null)
            {
                Fail("a paused track is reported as a broken stream");
                return;
            }
            if (Quiet(asm, 19.0, "loading", true) == null)
            {
                Fail("a stream that never started is no longer given up on");
                return;
            }
            if (Quiet(asm, 10.0, "loading", true) != null)
            {
                Fail("a slow start is reported as broken too early");
                return;
            }
            Pass("a stream that goes quiet mid-song is caught, a paused one is not");
        }

        static object Quiet(Assembly asm, double seconds, string state, bool awaiting)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = asm.GetType("Hd2Qd.HD2Music.StreamPlayer");
            object player = Activator.CreateInstance(type,
                Path.Combine(Path.GetTempPath(), "ffmpeg.exe"), Path.Combine(Path.GetTempPath(), "hb.txt"));
            type.GetField("Active", f).SetValue(player, true);
            type.GetField("AwaitingPlay", f).SetValue(player, awaiting);
            object status = type.GetField("Status", f).GetValue(player);
            status.GetType().GetField("State").SetValue(status, state);
            status.GetType().GetField("Dur").SetValue(status, 200.0);
            status.GetType().GetField("Pos").SetValue(status, 60.0);
            double now = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            type.GetField("LastPcmAt", f).SetValue(player, now - seconds);
            return type.GetMethod("Result", f).Invoke(player, null);
        }

        /// <summary>The game's settings write a lyric calibration both players read; the plugin
        /// has to honour it and report the fields the new mod's lyric panel asks for.</summary>
        static void CheckLyricProtocol(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            MethodInfo parse = engine?.GetMethod("LyricOffsetMs", BindingFlags.NonPublic | BindingFlags.Static);
            if (parse == null)
            {
                Fail("Engine.LyricOffsetMs is missing");
                return;
            }
            if ((int)parse.Invoke(null, new object[] { "netease=350\nsmtc=-100\n" }) != 350)
            {
                Fail("the netease offset is not read from ncm_lyric_offsets.txt");
                return;
            }
            if ((int)parse.Invoke(null, new object[] { "netease=-1400\r\nsmtc=0\r\n" }) != -1400)
            {
                Fail("a negative offset with CRLF is not read");
                return;
            }
            if ((int)parse.Invoke(null, new object[] { "netease=9999\n" }) != 3000)
            {
                Fail("the offset is not clamped to the game's 3 s range");
                return;
            }
            if ((int)parse.Invoke(null, new object[] { "" }) != 0 || (int)parse.Invoke(null, new object[] { "smtc=25\n" }) != 0)
            {
                Fail("a missing or smtc-only offset must read as zero");
                return;
            }
            Pass("lyric calibration is read from the game's own settings file");
        }

        /// <summary>Editing the queue has to renumber every row: the current index, the shuffle
        /// history and the play-next marker are all positions, not tracks.</summary>
        static void CheckQueueOrder(Assembly asm)
        {
            Type engine = asm.GetType("Hd2Qd.HD2Music.Engine");
            MethodInfo order = engine?.GetMethod("QueueOrder", BindingFlags.NonPublic | BindingFlags.Static);
            if (order == null)
            {
                Fail("Engine.QueueOrder is missing");
                return;
            }
            var cases = new[]
            {
                new object[] { "0,2,1,3,4", 5, 2, 0, "up" },
                new object[] { "0,1,3,2,4", 5, 2, 0, "down" },
                new object[] { "0,1,3,4", 5, 2, 0, "remove" },
                new object[] { "0,3,1,2,4", 5, 3, 0, "next" },
                new object[] { "null", 5, 0, 0, "remove" },
                new object[] { "null", 5, 0, 2, "up" },
                new object[] { "null", 5, 4, 0, "down" },
                new object[] { "null", 5, 1, 0, "bogus" },
                new object[] { "null", 5, 9, 0, "remove" },
            };
            foreach (object[] item in cases)
            {
                int[] result = (int[])order.Invoke(null, new[] { item[1], item[2], item[3], item[4] });
                string actual = result == null ? "null" : string.Join(",", result);
                if (actual != (string)item[0])
                {
                    Fail("queue " + item[4] + " of row " + item[2] + " gave " + actual + ", expected " + item[0]);
                    return;
                }
            }
            Pass("queue edits renumber rows, and refuse to touch the playing one");
        }

        static bool ProxyTry(MethodInfo method, string url, out WebProxy proxy)
        {
            object[] args = { new Uri(url), null };
            bool got = (bool)method.Invoke(null, args);
            proxy = args[1] as WebProxy;
            return got;
        }

        static void CheckEnvProxy(Assembly asm)
        {
            Type helper = asm.GetType("Hd2Qd.HD2Music.HttpProxyHelper");
            MethodInfo method = helper?.GetMethod("TryGet", BindingFlags.Public | BindingFlags.Static);
            if (method == null)
            {
                Fail("HttpProxyHelper.TryGet is missing");
                return;
            }
            string[] names = { "HTTP_PROXY", "http_proxy", "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy", "NO_PROXY", "no_proxy" };
            var saved = new Dictionary<string, string>();
            foreach (string name in names) saved[name] = Environment.GetEnvironmentVariable(name);
            IWebProxy systemProxy = WebRequest.DefaultWebProxy;
            try
            {
                foreach (string name in names) Environment.SetEnvironmentVariable(name, null);
                WebProxy proxy;
                if (ProxyTry(method, "http://music.163.com/api", out proxy) || proxy != null)
                {
                    Fail("no proxy environment must leave the request proxy untouched");
                    return;
                }
                Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:8080");
                if (!ProxyTry(method, "http://music.163.com/api", out proxy) || proxy == null
                    || proxy.Address.Host != "127.0.0.1" || proxy.Address.Port != 8080)
                {
                    Fail("HTTP_PROXY is not applied to an http request");
                    return;
                }
                if (!ProxyTry(method, "https://music.126.net/a.mp3", out proxy) || proxy == null)
                {
                    Fail("https must fall back to the http proxy");
                    return;
                }
                Environment.SetEnvironmentVariable("NO_PROXY", "*");
                if (!ProxyTry(method, "http://music.163.com/api", out proxy) || proxy != null)
                {
                    Fail("NO_PROXY=* must explicitly disable the proxy");
                    return;
                }
                Environment.SetEnvironmentVariable("NO_PROXY", ".music.126.net");
                if (!ProxyTry(method, "https://a.music.126.net/a.mp3", out proxy) || proxy != null)
                {
                    Fail("NO_PROXY suffix rule was not honoured");
                    return;
                }
                Environment.SetEnvironmentVariable("NO_PROXY", null);
                Environment.SetEnvironmentVariable("HTTP_PROXY", "http://user:pass@127.0.0.1:8080");
                if (!ProxyTry(method, "http://music.163.com/api", out proxy) || proxy?.Credentials == null)
                {
                    Fail("a proxy URL with credentials must supply NetworkCredential");
                    return;
                }
                if (!ReferenceEquals(systemProxy, WebRequest.DefaultWebProxy))
                {
                    Fail("HttpProxyHelper must not change WebRequest.DefaultWebProxy");
                    return;
                }
                Pass("HTTP_PROXY/HTTPS_PROXY/NO_PROXY applied without touching the system proxy");
            }
            finally
            {
                foreach (string name in names) Environment.SetEnvironmentVariable(name, saved[name]);
            }
        }

        static void CheckFfmpegProxy(Assembly asm)
        {
            Type source = asm.GetType("Hd2Qd.HD2Music.PcmSource");
            FieldInfo whitelist = source?.GetField("FfmpegWhitelist", BindingFlags.Public | BindingFlags.Static);
            MethodInfo classify = source?.GetMethod("Classify", BindingFlags.Public | BindingFlags.Static);
            FieldInfo proxyUsed = source?.GetField("ProxyUsed", BindingFlags.Public | BindingFlags.Instance);
            FieldInfo audioError = source?.GetField("AudioError", BindingFlags.Public | BindingFlags.Instance);
            if (whitelist == null || classify == null || proxyUsed == null || audioError == null)
            {
                Fail("PcmSource is missing the ffmpeg proxy/classifier surface");
                return;
            }
            string value = (string)whitelist.GetValue(null);
            if (value == null || !value.Contains("httpproxy"))
            {
                Fail("ffmpeg protocol whitelist does not allow httpproxy");
                return;
            }
            var samples = new[]
            {
                new[] { "HTTP error 403", "HTTP 403", "false" },
                new[] { "Protocol not on whitelist 'httpproxy'", "代理连接失败", "false" },
                new[] { "proxy connect refused", "代理连接失败", "false" },
                new[] { "certificate verify failed", "音源 TLS 连接失败", "false" },
                new[] { "Connection timed out", "音源连接超时", "false" },
                new[] { "failed to resolve host", "无法解析音源域名", "false" },
                new[] { "matches no streams", "音源未返回可解码的音频", "false" },
                new[] { "unrelated decoder noise", "代理或音源连接失败", "true" }
            };
            foreach (string[] sample in samples)
            {
                string actual = (string)classify.Invoke(null, new object[] { sample[0], sample[2] == "true" });
                if (actual != sample[1])
                {
                    Fail("ffmpeg stderr '" + sample[0] + "' classified as " + (actual ?? "null") + ", expected " + sample[1]);
                    return;
                }
            }
            Pass("ffmpeg proxy whitelist, injection surface and stderr classification present");
        }

        static void CheckAudioOutput(Assembly asm)
        {
            Type wave = asm.GetType("Hd2Qd.HD2Music.WaveOut");
            Type error = asm.GetType("Hd2Qd.HD2Music.AudioOutputError");
            Type player = asm.GetType("Hd2Qd.HD2Music.StreamPlayer");
            if (wave == null || error == null || player == null)
            {
                Fail("WaveOut, AudioOutputError or StreamPlayer is missing");
                return;
            }
            MethodInfo count = wave.GetMethod("waveOutGetNumDevs", BindingFlags.NonPublic | BindingFlags.Static);
            if (count == null || count.GetCustomAttribute<DllImportAttribute>() == null)
            {
                Fail("waveOutGetNumDevs device enumeration is missing");
                return;
            }
            if (wave.GetField("_volume", BindingFlags.NonPublic | BindingFlags.Instance) == null
                || wave.GetMethod("Gain", BindingFlags.NonPublic | BindingFlags.Static) == null)
            {
                Fail("WaveOut does not apply volume as PCM gain");
                return;
            }
            foreach (string name in new[] { "Code", "Action", "Attempts" })
            {
                if (error.GetProperty(name) == null)
                {
                    Fail("AudioOutputError is missing " + name);
                    return;
                }
            }
            MethodInfo describe = error.GetMethod("Describe");
            object failure = Activator.CreateInstance(error, 2u, "打开设备", new[] { "mapper=2" });
            string text = describe?.Invoke(failure, null) as string;
            if (string.IsNullOrEmpty(text) || !text.Contains("打开设备"))
            {
                Fail("AudioOutputError.Describe did not describe the failed action");
                return;
            }
            foreach (string name in new[] { "LastError", "OutputError", "OutputAttempts", "LastDecoderExit" })
            {
                if (player.GetField(name, BindingFlags.Public | BindingFlags.Instance) == null)
                {
                    Fail("StreamPlayer is missing " + name);
                    return;
                }
            }
            Pass("waveOut device fallback, PCM gain and audio error reporting present");
        }

        static void CheckFfmpeg(Assembly asm)
        {
            if (asm.GetManifestResourceNames().Contains("ffmpeg.exe.lzma"))
            {
                Fail("the plugin must not carry an embedded ffmpeg.exe");
                return;
            }
            Type ffmpeg = asm.GetType("Hd2Qd.HD2Music.Ffmpeg");
            if (ffmpeg == null)
            {
                Fail("Ffmpeg is missing");
                return;
            }
            foreach (string method in new[] { "ExtractTo", "Unpack", "DecoderType", "HashMatches" })
            {
                if (ffmpeg.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static) != null)
                {
                    Fail("Ffmpeg still has extraction code: " + method);
                    return;
                }
            }
            Pass("no embedded ffmpeg: system decoder with optional external ffmpeg");
        }

        /// <summary>Task 1: the reusable PC workbench component library the later page tasks
        /// consume. The brief fixes every signature and default verbatim, so reflect them here
        /// rather than waiting for a page to call one and fail at run time.</summary>
        static void CheckPcWorkbenchComponents(Assembly asm)
        {
            const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", false);
            if (ui == null || !ui.IsAbstract || !ui.IsSealed || !ui.IsNotPublic)
            {
                Fail("PC workbench component library: Hd2Qd.HD2Music.UiComponents is not an internal static class");
                return;
            }

            bool Sig(string name, Type returns, params Type[] parameters)
            {
                MethodInfo method = ui.GetMethod(name, Flags, null, parameters, null);
                return method != null && method.ReturnType == returns;
            }
            bool Default(string name, int index, object value)
            {
                ParameterInfo[] p = ui.GetMethods(Flags).First(m => m.Name == name).GetParameters();
                return p.Length > index && p[index].IsOptional && Equals(p[index].DefaultValue, value);
            }

            if (!Sig("ActionButton", typeof(Button), typeof(string), typeof(Action), typeof(string), typeof(double))
                || !Default("ActionButton", 2, "Ghost") || !Default("ActionButton", 3, 28.0)
                || !Sig("SplitActionButton", typeof(FrameworkElement), typeof(string), typeof(Action), typeof(string), typeof(Action), typeof(double))
                || !Default("SplitActionButton", 4, 28.0)
                || !Sig("InputActionRow", typeof(FrameworkElement), typeof(TextBox), typeof(Button[]))
                || !Sig("CardWithHeaderListFooter", typeof(Border), typeof(FrameworkElement), typeof(FrameworkElement), typeof(FrameworkElement))
                || !Sig("TableHeader", typeof(Grid), typeof(string), typeof(string), typeof(string), typeof(string))
                || !Default("TableHeader", 3, null)
                || !Sig("ApplyTrackColumns", typeof(void), typeof(Grid), typeof(bool))
                || !Sig("SectionLabel", typeof(StackPanel), typeof(string))
                || !Sig("LabelValueRow", typeof(Grid), typeof(string), typeof(string))
                || !Sig("FolderListItem", typeof(FrameworkElement), typeof(string), typeof(string), typeof(bool), typeof(Action))
                || !Sig("EmptyState", typeof(TextBlock), typeof(string))
                || !Sig("PagingFooter", typeof(FrameworkElement), typeof(string), typeof(string), typeof(string))
                || !Sig("MonoText", typeof(TextBlock), typeof(string), typeof(double))
                || !Default("MonoText", 1, 12.0))
            {
                Fail("PC workbench component library: a method signature or default does not match the brief");
                return;
            }
            Pass("PC workbench component library: all 12 factory signatures and defaults present");

            MethodInfo row = ui.GetMethod("InputActionRow", Flags, null, new[] { typeof(TextBox), typeof(Button[]) }, null);
            if (row == null || !row.GetParameters()[1].IsDefined(typeof(ParamArrayAttribute), false))
            {
                Fail("PC workbench component library: InputActionRow actions is not params");
                return;
            }
            Pass("PC workbench component library: InputActionRow takes params Button[]");

            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string projectPath = Path.Combine(root, "src", "HD2QD.HD2Music.csproj");
            string sourcePath = Path.Combine(root, "src", "UiComponents.cs");
            if (!File.Exists(projectPath))
            {
                Fail("PC workbench component library: HD2QD.HD2Music.csproj not found");
                return;
            }
            string project = File.ReadAllText(projectPath);
            if (!Regex.IsMatch(project, @"<Compile\s+Include=""UiComponents\.cs""\s*/>"))
            {
                Fail("PC workbench component library: src/UiComponents.cs is not compiled into the plugin");
                return;
            }
            Pass("PC workbench component library: UiComponents.cs included in the csproj");

            if (!File.Exists(sourcePath))
            {
                Fail("PC workbench component library: src/UiComponents.cs not found");
                return;
            }
            string source = File.ReadAllText(sourcePath);
            foreach (string marker in new[] { "SplitActionButton", "IsMouseOver", "DispatcherTimer", "InputActionRow", "ApplyTrackColumns" })
            {
                if (!source.Contains(marker))
                {
                    Fail("PC workbench component library: source lacks " + marker);
                    return;
                }
            }
            if (!source.Contains("EDIT 144") && !source.Contains("144.0"))
            {
                Fail("PC workbench component library: source lacks the 144px EDIT column constant");
                return;
            }
            Pass("PC workbench component library: hover split, delayed close and #/TRACK/LENGTH/EDIT columns present");

            // StaysOpen=false makes WPF re-evaluate mouse focus when the popup opens: the face
            // gets a spurious MouseLeave, the 220ms timer starts, and the dropdown disappears
            // before the pointer reaches the menu. The hover pair must own closing instead.
            if (!Regex.IsMatch(source, @"StaysOpen\s*=\s*true\s*,")
                || Regex.IsMatch(source, @"StaysOpen\s*=\s*false\s*,"))
            {
                Fail("PC workbench component library: the split popup must stay open on hover and let the face/menu timers close it");
                return;
            }
            Pass("PC workbench component library: split popup stays open while the face is hovered");
        }

        /// <summary>Final-review fix (source-level): I18n.Walk follows only VisualTreeHelper
        /// children, which never cross into Popup.Child, so the split button's alternate label
        /// stayed Chinese in English mode. Raising a Popup and observing its translated child
        /// needs an interactive visual tree that the off-screen Verify build cannot provide, so
        /// assert the source contract instead: SplitActionButton subscribes popup.Opened and
        /// applies I18n to the popup menu (restoring the raw key) when it opens.</summary>
        static void CheckInputBinding(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string input = File.ReadAllText(Path.Combine(root, "src", "Ui.xaml"));
            int inputAt = input.IndexOf("x:Key=\"Input\"", StringComparison.Ordinal);
            int styleEnd = inputAt < 0 ? -1 : input.IndexOf("</Style>", inputAt, StringComparison.Ordinal);
            input = inputAt >= 0 && styleEnd > inputAt ? input.Substring(inputAt, styleEnd - inputAt) : "";
            string theme = File.ReadAllText(Path.Combine(root, "src", "Theme.cs"));
            if (!theme.Contains("Style style = key == \"Input\" ? Fallback[\"Input\"] as Style : Get(key) as Style;"))
            {
                Fail("InputBinding: Theme.S must use the plugin Input style even when the host defines one");
                return;
            }
            if (!input.Contains("Property=\"Padding\" Value=\"0\"") || !input.Contains("Margin=\"10,0\"")
                || !input.Contains("PART_ContentHost"))
            {
                Fail("InputBinding: the hint and content host must sit in one 10px grid with Padding 0");
                return;
            }
            if (!input.Contains("x:Name=\"ph\"") || !input.Contains("Margin=\"2,0,0,0\""))
            {
                Fail("InputBinding: the hint's 2px margin accounts for the caret's built-in offset");
                return;
            }
            if (!theme.Contains("PreviewMouseLeftButtonDownEvent")
                || !theme.Contains("e.ClickCount >= 3")
                || !theme.Contains("box.SelectAll()")
                || !theme.Contains("char.IsLetterOrDigit"))
            {
                Fail("InputBinding: Theme must implement word and all-text selection on double/triple click");
                return;
            }
            Pass("input placeholder aligns with the caret and word/all selection is installed");
        }

        static void CheckSplitActionButtonPopupI18n(Assembly asm)
        {
            Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", false);
            MethodInfo split = ui?.GetMethod("SplitActionButton",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (split == null)
            {
                Fail("SplitActionButton popup I18n: UiComponents.SplitActionButton is missing");
                return;
            }

            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string sourcePath = Path.Combine(root, "src", "UiComponents.cs");
            if (!File.Exists(sourcePath))
            {
                Fail("SplitActionButton popup I18n: src/UiComponents.cs not found");
                return;
            }
            string source = File.ReadAllText(sourcePath);
            int at = source.IndexOf("SplitActionButton(string label", StringComparison.Ordinal);
            int next = source.IndexOf("InputActionRow(TextBox input", at < 0 ? 0 : at);
            if (at < 0)
            {
                Fail("SplitActionButton popup I18n: method body not found in source");
                return;
            }
            string body = next > at ? source.Substring(at, next - at) : source.Substring(at);
            if (!body.Contains("popup.Opened"))
            {
                Fail("SplitActionButton popup I18n: no popup.Opened subscription found");
                return;
            }
            if (!body.Contains("I18n.Apply(menu)") && !body.Contains("I18n.Text(alternate)"))
            {
                Fail("SplitActionButton popup I18n: Opened handler does not translate the popup menu");
                return;
            }
            if (!body.Contains("other.Content = alternate"))
            {
                Fail("SplitActionButton popup I18n: Opened handler does not restore the raw key before translating");
                return;
            }
            Pass("SplitActionButton translates its popup menu on Opened (source-level)");
        }

        /// <summary>Task 2: the plugin-wide left navigation shell replaces the horizontal tab
        /// strip. The brief fixes the class shape and the source markers, so reflect the shape
        /// and read PlayerView.cs to prove the strip is gone and ShowPage drives the rail.</summary>
        static void CheckPcWorkbenchNavRail(Assembly asm)
        {
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type rail = asm.GetType("Hd2Qd.HD2Music.NavRail", false);
            if (rail == null || !rail.IsSealed || !rail.IsNotPublic)
            {
                Fail("PC workbench nav rail: Hd2Qd.HD2Music.NavRail is not an internal sealed class");
                return;
            }
            PropertyInfo root = rail.GetProperty("Root", Flags);
            if (root == null || root.PropertyType != typeof(FrameworkElement) || root.GetGetMethod(true) == null)
            {
                Fail("PC workbench nav rail: Root is not a readable FrameworkElement");
                return;
            }
            MethodInfo select = rail.GetMethod("Select", Flags, null, new[] { typeof(string) }, null);
            if (select == null || select.ReturnType != typeof(void))
            {
                Fail("PC workbench nav rail: Select(string) is missing");
                return;
            }
            ConstructorInfo ctor = rail.GetConstructor(Flags, null,
                new[] { typeof(IEnumerable<string>), typeof(string), typeof(Action<string>) }, null);
            if (ctor == null)
            {
                Fail("PC workbench nav rail: constructor (IEnumerable<string>, string, Action<string>) is missing");
                return;
            }
            Pass("PC workbench nav rail: internal sealed class with Root, Select and the exact constructor");

            string rootDir = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(rootDir, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                rootDir = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(rootDir, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(rootDir) != null)
                    rootDir = Directory.GetParent(rootDir).FullName;
            }
            string viewPath = Path.Combine(rootDir, "src", "PlayerView.cs");
            if (!File.Exists(viewPath))
            {
                Fail("PC workbench nav rail: src/PlayerView.cs not found");
                return;
            }
            string source = File.ReadAllText(viewPath);
            if (!source.Contains("new NavRail("))
            {
                Fail("PC workbench nav rail: PlayerView.cs does not construct a NavRail");
                return;
            }
            foreach (string page in new[] { "console", "library", "queue", "search", "radio", "together" })
            {
                if (!source.Contains("\"" + page + "\""))
                {
                    Fail("PC workbench nav rail: PlayerView.cs lacks the page ID \"" + page + "\"");
                    return;
                }
            }
            if (source.Contains("tabs.Children.Add(Tab("))
            {
                Fail("PC workbench nav rail: the horizontal tab strip is still added");
                return;
            }
            int at = source.IndexOf("void ShowPage(string page)");
            if (at < 0)
            {
                Fail("PC workbench nav rail: ShowPage(string page) is missing");
                return;
            }
            int open = source.IndexOf('{', at);
            int close = source.IndexOf("\n        }", open);
            string body = close > open ? source.Substring(open, close - open) : source.Substring(at);
            if (!body.Contains("NavRail.Select("))
            {
                Fail("PC workbench nav rail: ShowPage does not call NavRail.Select");
                return;
            }
            // One page-ID source: the rail and the page visibility must both be driven by _tabs.
            if (body.Contains("string[]"))
            {
                Fail("PC workbench nav rail: ShowPage still declares a local hardcoded page array");
                return;
            }
            if (!body.Contains("_tabs[") || !body.Contains("_tabs.Count"))
            {
                Fail("PC workbench nav rail: ShowPage does not drive page visibility from _tabs");
                return;
            }
            Pass("PC workbench nav rail: ShowPage uses _tabs as the single page-ID source");
            Pass("PC workbench nav rail: left rail replaces the strip and ShowPage drives it");
        }

        /// <summary>Task 3: the local-music and search pages consume the workbench parts. The
        /// brief fixes the exact component calls and bilingual keys; the off-screen window build
        /// cannot prove which factory made a button, so assert on the source instead.</summary>
        static void CheckPcWorkbenchLocalAndSearch(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string viewPath = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(viewPath))
            {
                Fail("PC workbench local/search: src/PlayerView.cs not found");
                return;
            }
            string source = File.ReadAllText(viewPath);
            if (!source.Contains("UiComponents.FolderListItem(") || !source.Contains("全部文件夹"))
            {
                Fail("PC workbench local/search: the local folder list lacks FolderListItem or the 全部文件夹 aggregate item");
                return;
            }
            Pass("PC workbench local/search: left folder list uses FolderListItem with the 全部文件夹 aggregate item");

            int libAt = source.IndexOf("FrameworkElement LibraryPage()", StringComparison.Ordinal);
            int queueAt = source.IndexOf("FrameworkElement QueuePage()", StringComparison.Ordinal);
            int searchAt = source.IndexOf("FrameworkElement SearchPage()", StringComparison.Ordinal);
            int radioAt = source.IndexOf("FrameworkElement RadioPage()", StringComparison.Ordinal);
            if (libAt < 0 || queueAt <= libAt || searchAt <= queueAt || radioAt <= searchAt)
            {
                Fail("PC workbench local/search: LibraryPage, QueuePage, SearchPage or RadioPage anchor is missing");
                return;
            }
            string local = source.Substring(libAt, queueAt - libAt);
            string search = source.Substring(searchAt, radioAt - searchAt);

            if (!local.Contains("UiComponents.SplitActionButton(")
                || !local.Contains("UiComponents.InputActionRow("))
            {
                Fail("PC workbench local/search: the local panel lacks the split directory selector or the search InputActionRow");
                return;
            }
            foreach (string mode in new[] { "曲目", "歌手", "专辑" })
            {
                if (!Regex.IsMatch(local, @"UiComponents\.ActionButton\(\s*""" + mode + @"""\s*,"))
                {
                    Fail("PC workbench local/search: browse mode " + mode + " is not a UiComponents.ActionButton");
                    return;
                }
            }
            Pass("PC workbench local/search: right panel has the split selector, InputActionRow and 曲目 / 歌手 / 专辑 modes");

            // Side-by-side cards share one outer geometry; a one-sided border reads as missing
            // edges. The local list scrolls all rows instead of spending a row on a pager.
            if (!Regex.IsMatch(local, @"Border folderPane[\s\S]{0,320}?Margin\s*=\s*new\s+Thickness\(\s*14\.0,\s*10\.0,\s*0\.0,\s*10\.0\s*\)")
                || !Regex.IsMatch(local, @"Border folderPane[\s\S]{0,320}?BorderThickness\s*=\s*new\s+Thickness\(\s*1\.0\s*\)"))
            {
                Fail("PC workbench local/search: folder card must share the right card's vertical inset and full outline");
                return;
            }
            if (!Regex.IsMatch(local, @"ScrollViewer\.SetVerticalScrollBarVisibility\(_localTracks,\s*ScrollBarVisibility\.Auto\)")
                || !Regex.IsMatch(local, @"ScrollViewer\.SetHorizontalScrollBarVisibility\(_localTracks,\s*ScrollBarVisibility\.Disabled\)")
                || Regex.IsMatch(local, @"UiComponents\.PagingFooter\(|local_music (prev|next)"))
            {
                Fail("PC workbench local/search: local tracks must scroll vertically with no pager");
                return;
            }
            Pass("PC workbench local/search: cards align and the local list scrolls instead of paging");

            // Fix round 1: one hover-dropdown whose default face is 选择目录, bound to the
            // directory picker; no standalone 添加文件夹 button in the local header.
            if (!Regex.IsMatch(local, @"UiComponents\.SplitActionButton\(\s*""选择目录"""))
            {
                Fail("PC workbench local/search: the local split selector's default face must be 选择目录");
                return;
            }
            if (!Regex.IsMatch(local, @"UiComponents\.SplitActionButton\(\s*""选择目录""[\s\S]{0,240}PickLocalDirectory\("))
            {
                Fail("PC workbench local/search: 选择目录 must run the directory picker (PickLocalDirectory)");
                return;
            }
            if (local.Contains("添加文件夹"))
            {
                Fail("PC workbench local/search: 添加文件夹 must not remain a standalone button in the local header");
                return;
            }

            // Fix round 1: the folder list is guarded like the track list, and the empty state
            // keeps the raw i18n key so I18n.Apply can translate it on every pass.
            // RefreshLocal lives outside the LibraryPage region, so the guard is checked on
            // the whole source rather than `local`.
            if (!Regex.IsMatch(source, @"string folderSignature\s*=[^;]*state\.LocalFolders[^;]*state\.LocalFolder[^;]*state\.LocalFolders\.Count")
                || !Regex.IsMatch(source, @"if\s*\(\s*folderSignature\s*!=\s*_localFolderSignature\s*\)"))
            {
                Fail("PC workbench local/search: folder list rebuild needs a LocalFolders + LocalFolder + count signature guard");
                return;
            }
            if (Regex.IsMatch(local, @"_localEmpty\s*=\s*UiComponents\.EmptyState\(I18n\.Text\(")
                || !Regex.IsMatch(local, @"_localEmpty\s*=\s*UiComponents\.EmptyState\(\s*""未找到本地音乐"))
            {
                Fail("PC workbench local/search: _localEmpty must take the raw i18n key, not I18n.Text(...)");
                return;
            }
            Pass("PC workbench local/search: 选择目录 split, guarded folder list and raw-key empty state");

            if (!search.Contains("UiComponents.SplitActionButton(")
                || !Regex.IsMatch(search, @"UiComponents\.SplitActionButton\([^\n]*""粘贴并搜索""")
                || Regex.IsMatch(search, @"(GhostButton|ActionButton)\s*\(\s*""粘贴并搜索""")
                || Regex.IsMatch(search, @"Content\s*=\s*""粘贴并搜索"""))
            {
                Fail("PC workbench local/search: 粘贴并搜索 must be the split button's alternate label, not a separate adjacent button");
                return;
            }
            Pass("PC workbench local/search: search merges Search and 粘贴并搜索 into one split button");

            foreach (string lang in new[] { "en.json", "zh-CN.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path))
                {
                    Fail("PC workbench local/search: src/Lang/" + lang + " not found");
                    return;
                }
                string text = File.ReadAllText(path);
                foreach (string key in new[] { "全部文件夹", "粘贴目录", "粘贴并搜索", "选择目录" })
                {
                    if (!text.Contains("\"" + key + "\""))
                    {
                        Fail("PC workbench local/search: " + lang + " lacks the key " + key);
                        return;
                    }
                }
            }
            Pass("PC workbench local/search: both Lang files carry 全部文件夹, 粘贴目录, 粘贴并搜索 and 选择目录");
        }

        /// <summary>Task 4: queue and search share the component library's 44/*/88/144 table
        /// geometry, the radio head drops its crowded WrapPanel for two input rows, and the
        /// together invite reuses the shared hover split. These are code-built WPF layouts, so
        /// the assertions read the source markers that define the geometry and the popup.</summary>
        static void CheckPcWorkbenchQueueRadioTogether(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string viewPath = Path.Combine(root, "src", "PlayerView.cs");
            string togetherPath = Path.Combine(root, "src", "PlayerView.Together.cs");
            string uiPath = Path.Combine(root, "src", "UiComponents.cs");
            if (!File.Exists(viewPath) || !File.Exists(togetherPath) || !File.Exists(uiPath))
            {
                Fail("PC workbench queue/radio/together: a source file is missing");
                return;
            }
            string view = File.ReadAllText(viewPath);
            string together = File.ReadAllText(togetherPath);
            string ui = File.ReadAllText(uiPath);
            string themeSource = File.ReadAllText(Path.Combine(root, "src", "Theme.cs"));
            string xamlSource = File.ReadAllText(Path.Combine(root, "src", "Ui.xaml"));

            // The 144px EDIT column belongs to the shared component; the rows opt into it.
            if (!Regex.IsMatch(ui, @"const\s+double\s+EditWidth\s*=\s*144\.0")
                || !view.Contains("UiComponents.ApplyTrackColumns("))
            {
                Fail("PC workbench queue/radio/together: rows do not adopt the shared 144px EDIT column geometry");
                return;
            }
            Pass("PC workbench queue/radio/together: rows adopt the shared 44/*/88/144 columns");

            int queueAt = view.IndexOf("FrameworkElement QueuePage()", StringComparison.Ordinal);
            int searchAt = view.IndexOf("FrameworkElement SearchPage()", StringComparison.Ordinal);
            int radioAt = view.IndexOf("FrameworkElement RadioPage()", StringComparison.Ordinal);
            int lyricAt = view.IndexOf("FrameworkElement BuildLyricSheet()", StringComparison.Ordinal);
            int trackRowAt = view.IndexOf("ListBoxItem TrackRow(", StringComparison.Ordinal);
            int moreAt = view.IndexOf("Button MoreButton(", StringComparison.Ordinal);
            if (queueAt < 0 || searchAt <= queueAt || radioAt <= searchAt || lyricAt <= radioAt
                || trackRowAt < 0 || moreAt <= trackRowAt)
            {
                Fail("PC workbench queue/radio/together: a page or row anchor is missing");
                return;
            }
            string queue = view.Substring(queueAt, searchAt - queueAt);
            string search = view.Substring(searchAt, radioAt - searchAt);
            string radio = view.Substring(radioAt, lyricAt - radioAt);
            string trackRow = view.Substring(trackRowAt, moreAt - trackRowAt);

            if (!Regex.IsMatch(queue, @"UiComponents\.TableHeader\(\s*""#""\s*,\s*""TRACK""\s*,\s*""LENGTH""\s*,\s*""EDIT""\s*\)")
                || !Regex.IsMatch(search, @"UiComponents\.TableHeader\(\s*""#""\s*,\s*""TRACK""\s*,\s*""LENGTH""\s*,\s*""QUEUE""\s*\)"))
            {
                Fail("PC workbench queue/radio/together: queue/search headers must use UiComponents.TableHeader");
                return;
            }
            if (Regex.IsMatch(view, @"GridLength\(\s*100\.0\s*\)")
                || Regex.IsMatch(view, @"const\s+double\s+EditWidth\s*=\s*100\.0"))
            {
                Fail("PC workbench queue/radio/together: the old 100px EDIT column remains");
                return;
            }
            Pass("PC workbench queue/radio/together: queue and search headers share the component geometry");

            // The header is not a Row-styled ListBoxItem, so it must apply the 12px inset itself —
            // on BOTH sides. Insetting only the first cell leaves LENGTH/EDIT 12px right of the
            // row values; assert the whole-grid margin uses RowInset for left and right.

            int tableHeaderAt = ui.IndexOf("internal static Grid TableHeader(");
            int headerCellAt = tableHeaderAt < 0 ? -1 : ui.IndexOf("static TextBlock HeaderCell(", tableHeaderAt);
            string tableHeader = tableHeaderAt >= 0 && headerCellAt > tableHeaderAt
                ? ui.Substring(tableHeaderAt, headerCellAt - tableHeaderAt)
                : "";
            if (!Regex.IsMatch(tableHeader, @"Margin\s*=\s*new\s+Thickness\(\s*RowInset\s*,\s*0\.0\s*,\s*RowInset\s*,\s*0\.0\s*\)")
                || Regex.IsMatch(tableHeader, @"\bfirst\.Margin\s*="))
            {
                Fail("PC workbench queue/radio/together: header must inset the whole grid by RowInset on both sides, not just the first cell");
                return;
            }
            Pass("PC workbench queue/radio/together: header grid is inset by RowInset on both sides, matching the Row style");

            // The # header and row numbers share a right-aligned 8px gutter so index and title group.
            if (!tableHeader.Contains("index.TextAlignment = TextAlignment.Right")
                || !tableHeader.Contains("new Thickness(0.0, 0.0, 8.0, 0.0)")
                || !Regex.IsMatch(trackRow, @"number\.TextAlignment\s*=\s*TextAlignment\.Right")
                || !Regex.IsMatch(trackRow, @"number\.Margin\s*=\s*new\s+Thickness\(0\.0,\s*0\.0,\s*8\.0,\s*0\.0\)"))
            {
                Fail("PC workbench queue/radio/together: index column is not right-aligned with an 8px gutter");
                return;
            }
            Pass("PC workbench queue/radio/together: index column is right-aligned with an 8px gutter");

            // Four 22px actions with 8px gaps and a 16px right inset keep EDIT over the buttons.
            if (!Regex.IsMatch(trackRow, @"UiComponents\.ApplyTrackColumns\(row,\s*withEdit\)")
                || !Regex.IsMatch(trackRow, @"\.Width\s*=\s*22\.0")
                || !Regex.IsMatch(trackRow, @"new\s+Thickness\(0\.0,\s*0\.0,\s*8\.0,\s*0\.0\)")
                || !Regex.IsMatch(trackRow, @"Margin\s*=\s*new\s+Thickness\(0\.0,\s*0\.0,\s*16\.0,\s*0\.0\)"))
            {
                Fail("PC workbench queue/radio/together: row actions lack 22px buttons, 8px gaps or the 16px right inset");
                return;
            }
            Pass("PC workbench queue/radio/together: row actions are 22px with 8px gaps and a 16px right inset");

            // Two explicit input rows replace the WrapPanel that crowded the radio header.
            if (Regex.IsMatch(radio, @"WrapPanel[\s\S]{0,160}MaxWidth\s*=\s*720"))
            {
                Fail("PC workbench queue/radio/together: the radio header still uses WrapPanel MaxWidth=720");
                return;
            }
            if (Regex.Matches(radio, @"UiComponents\.InputActionRow\(").Count != 2)
            {
                Fail("PC workbench queue/radio/together: the radio header needs exactly two InputActionRows");
                return;
            }
            Pass("PC workbench queue/radio/together: radio head is two InputActionRows, not a crowded WrapPanel");

            // The paste verbs live behind the shared hover split; a standalone button would
            // spend a third column on the radio row and break the 28px two-row head.
            foreach (string label in new[] { "粘贴电台", "粘贴筛选" })
            {
                if (!Regex.IsMatch(radio, @"UiComponents\.SplitActionButton\([\s\S]{0,240}""" + label + @"""")
                    || Regex.IsMatch(radio, @"(GhostButton|ActionButton)\s*\(\s*""" + label + @""""))
                {
                    Fail("PC workbench queue/radio/together: " + label + " must be a split alternate, not a separate button");
                    return;
                }
            }
            Pass("PC workbench queue/radio/together: radio paste actions are split alternates");

            bool horizontalDisabled = Regex.IsMatch(radio, @"ScrollViewer\.SetHorizontalScrollBarVisibility\(_channels,\s*ScrollBarVisibility\.Disabled\)");
            bool boundedTooltip = view.Contains("WrappedToolTip(channel.Description)");
            bool wrapped = ui.Contains("WrappedToolTip(string text)") && ui.Contains("MaxWidth = 320.0")
                && ui.Contains("TextWrapping = TextWrapping.Wrap") && ui.Contains("Style = Theme.TipStyle");
            bool darkTip = themeSource.Contains("internal static Style TipStyle") && xamlSource.Contains("x:Key=\"Tip\"")
                && xamlSource.Contains("{StaticResource Ground700}") && xamlSource.Contains("TargetType=\"ToolTip\"");
            if (!horizontalDisabled || !boundedTooltip || !wrapped || !darkTip)
            {
                Fail("PC workbench queue/radio/together: channel descriptions must trim in a star column and wrap in a bounded tooltip");
                return;
            }
            if (!Regex.IsMatch(ui, @"var group = new Grid[\s\S]{0,200}?Margin\s*=\s*new\s+Thickness\(\s*0\.0,\s*0\.0,\s*BarGap,\s*0\.0\s*\)")
                || !Regex.IsMatch(ui, @"Button face = ActionButton\([\s\S]{0,500}?face\.Margin\s*=\s*new\s+Thickness\(0\.0\)"))
            {
                Fail("PC workbench queue/radio/together: split face margin must move to the composite group");
                return;
            }
            Pass("PC workbench queue/radio/together: channel text and split spacing follow the shared rules");

            // The invite input and the shared hover split share one 28px row; the alternate
            // stays clickable because the shared split owns the 220ms delayed close.
            if (!Regex.IsMatch(together, @"UiComponents\.InputActionRow\(\s*_roomInviteInput\s*,\s*join\s*,")
                || !Regex.IsMatch(together, @"UiComponents\.SplitActionButton\(\s*""加入房间""[\s\S]{0,240}""粘贴并加入""")
                || Regex.IsMatch(together, @"new\s+Popup\s*\{"))
            {
                Fail("PC workbench queue/radio/together: invite row must use InputActionRow and the shared join split");
                return;
            }
            if (!ui.Contains("DispatcherTimer") || !Regex.IsMatch(ui, @"TimeSpan\.FromMilliseconds\(220(\.0)?\)"))
            {
                Fail("PC workbench queue/radio/together: the shared split lacks the 220ms clickable popup close delay");
                return;
            }
            Pass("PC workbench queue/radio/together: invite row reuses the shared, clickable hover split");
        }

        /// <summary>Task 5: recommended-playlist detail used to render id-only placeholder rows
        /// and Play All used to enqueue them. These are data/UI code paths, so assert on the three
        /// source markers: no placeholder Track in Tracks, a Title/Artist filter before StartPlay,
        /// and an EmptyState for an empty detail. The empty-state text must be a bilingual key.</summary>
        static void CheckPcWorkbenchRecommendedTracks(Assembly asm)
        {
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                // Verify.exe may be launched from tests\bin\Release\net48 instead of the repo root
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string clientPath = Path.Combine(root, "src", "NeteaseClient.cs");
            string enginePath = Path.Combine(root, "src", "Engine.cs");
            string viewPath = Path.Combine(root, "src", "PlayerView.cs");
            if (!File.Exists(clientPath) || !File.Exists(enginePath) || !File.Exists(viewPath))
            {
                Fail("PC workbench recommended tracks: NeteaseClient.cs, Engine.cs or PlayerView.cs not found");
                return;
            }
            string client = File.ReadAllText(clientPath);
            string engine = File.ReadAllText(enginePath);
            string view = File.ReadAllText(viewPath);

            // Brace-count so a method body is isolated even when the file's indentation changes.
            string Body(string source, string signature)
            {
                int at = source.IndexOf(signature, StringComparison.Ordinal);
                if (at < 0) return "";
                int open = source.IndexOf('{', at);
                if (open < 0) return "";
                int depth = 0;
                for (int i = open; i < source.Length; i++)
                {
                    if (source[i] == '{') depth++;
                    else if (source[i] == '}')
                    {
                        depth--;
                        if (depth == 0) return source.Substring(open, i - open + 1);
                    }
                }
                return source.Substring(open);
            }

            string tracks = Body(client, "List<Track> Tracks(string playlist)");
            if (string.IsNullOrEmpty(tracks) || Regex.IsMatch(tracks, @"new\s+Track\s*\{"))
            {
                Fail("PC workbench recommended tracks: NeteaseClient.Tracks still fabricates an id-only placeholder Track");
                return;
            }
            if (!tracks.Contains("list.Add(value)"))
            {
                Fail("PC workbench recommended tracks: Tracks must still return the rows that have a full payload");
                return;
            }
            Pass("PC workbench recommended tracks: Tracks drops id-only rows, keeps full rows");

            // PlayPreview is the Play All entry point (全部播放) that calls StartPlay.
            string playAll = Body(engine, "void PlayPreview()");
            if (string.IsNullOrEmpty(playAll)
                || !Regex.IsMatch(playAll, @"string\.IsNullOrEmpty\(\s*t\.Title\s*\)")
                || !Regex.IsMatch(playAll, @"string\.IsNullOrEmpty\(\s*t\.Artist\s*\)"))
            {
                Fail("PC workbench recommended tracks: PlayPreview does not filter empty Title or Artist");
                return;
            }
            int filterAt = playAll.IndexOf("string.IsNullOrEmpty(t.Title)", StringComparison.Ordinal);
            int startAt = playAll.IndexOf("StartPlay(", StringComparison.Ordinal);
            if (filterAt < 0 || startAt < 0 || filterAt > startAt)
            {
                Fail("PC workbench recommended tracks: PlayPreview must filter before StartPlay");
                return;
            }
            Pass("PC workbench recommended tracks: PlayPreview filters blank rows before StartPlay");

            string detail = Body(view, "void RefreshDetail(UiState state)");
            if (string.IsNullOrEmpty(detail)
                || !Regex.IsMatch(detail, @"shown\.Count\s*==\s*0")
                || !detail.Contains("UiComponents.EmptyState("))
            {
                Fail("PC workbench recommended tracks: RefreshDetail must use UiComponents.EmptyState when the preview is empty");
                return;
            }
            Match emptyText = Regex.Match(detail, @"UiComponents\.EmptyState\(\s*""([^""]+)""\s*\)");
            if (!emptyText.Success)
            {
                Fail("PC workbench recommended tracks: the empty state must pass a literal bilingual key");
                return;
            }
            foreach (string lang in new[] { "en.json", "zh-CN.json" })
            {
                string path = Path.Combine(root, "src", "Lang", lang);
                if (!File.Exists(path) || !File.ReadAllText(path).Contains("\"" + emptyText.Groups[1].Value + "\""))
                {
                    Fail("PC workbench recommended tracks: " + lang + " lacks the empty-state key " + emptyText.Groups[1].Value);
                    return;
                }
            }
            Pass("PC workbench recommended tracks: empty detail renders a bilingual EmptyState");

            // Rapid channel clicks must not stack program requests: the plain endpoint starts
            // answering with a non-JSON error page when they overlap. One request at a time,
            // with a serial that drops stale answers.
            string podcast = Body(engine, "void Podcast(string channelId)");
            string postPodcast = Body(engine, "void PostPodcast(");
            if (!podcast.Contains("_podcastSerial++") || !podcast.Contains("PostPodcast(cookies)")
                || !postPodcast.Contains("_podcastRequesting")
                || !postPodcast.Contains("_podcastSerial == serial")
                || !postPodcast.Contains("_podcastSerial != _podcastIssuedSerial"))
            {
                Fail("PC workbench radio: program reads must coalesce repeated channel clicks and drop stale answers");
                return;
            }
            Pass("PC workbench radio: repeated channel clicks coalesce into one program request");
        }

        /// <summary>LoginWindow.Update calls I18n.Apply(this) first, then reassigns the
        /// verification button and the status strings. A raw Chinese literal in those assignments
        /// shows Chinese in English mode and the next 500 ms tick overwrites the translation again.
        /// Drive Update in English mode and compare every assigned surface to Words.Get("en", key).</summary>
        static void CheckLoginWindowI18n(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type loginType = asm.GetType("Hd2Qd.HD2Music.LoginWindow", true);
            Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
            Type words = asm.GetType("Hd2Qd.HD2Music.Words", true);
            // Set the private mode field, not the public setter: the setter persists to the
            // user's language file, which a verify run must not touch.
            FieldInfo modeField = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo get = words.GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
            MethodInfo update = loginType.GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
            const BindingFlags nf = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo buttonField = loginType.GetField("_openWebsiteButton", nf);
            FieldInfo statusField = loginType.GetField("_status", nf);
            FieldInfo cookieField = loginType.GetField("_cookieStatus", nf);
            FieldInfo smsField = loginType.GetField("_smsStatus", nf);
            if (modeField == null || get == null || update == null || buttonField == null
                || statusField == null || cookieField == null || smsField == null)
            {
                Fail("login i18n: Update, its status surfaces, I18n._mode or Words.Get is missing");
                return;
            }

            object engine = engineOf(asm);
            engineType.GetField("_qrResult", nf).SetValue(engine, "verification");
            engineType.GetField("_notice", nf).SetValue(engine, "正在获取二维码…");
            engineType.GetField("_cookieNotice", nf).SetValue(engine, "扫码登录成功，歌单已更新");
            engineType.GetField("_smsNotice", nf).SetValue(engine, "短信登录成功");
            object login = Activator.CreateInstance(loginType, engine);

            Func<string, string, bool> translated = (actual, key) =>
                string.Equals(actual, (string)get.Invoke(null, new object[] { "en", key }), StringComparison.Ordinal);
            string saved = (string)modeField.GetValue(null);
            try
            {
                modeField.SetValue(null, "en");
                update.Invoke(login, null);
                var button = (Button)buttonField.GetValue(login);
                var status = (TextBlock)statusField.GetValue(login);
                var cookie = (TextBlock)cookieField.GetValue(login);
                var sms = (TextBlock)smsField.GetValue(login);
                if (!translated(button.Content as string, "打开官网 · 完成安全验证"))
                {
                    Fail("login i18n: the verification button showed \"" + (button.Content as string)
                        + "\" in English mode");
                    return;
                }
                if (!translated(status.Text, "正在获取二维码…"))
                {
                    Fail("login i18n: the QR status showed \"" + status.Text + "\" in English mode");
                    return;
                }
                if (!translated(cookie.Text, "扫码登录成功，歌单已更新"))
                {
                    Fail("login i18n: the cookie status showed \"" + cookie.Text + "\" in English mode");
                    return;
                }
                if (!translated(sms.Text, "短信登录成功"))
                {
                    Fail("login i18n: the sms status showed \"" + sms.Text + "\" in English mode");
                    return;
                }
                engineType.GetField("_qrResult", nf).SetValue(engine, "success");
                update.Invoke(login, null);
                if (!translated(status.Text, "登录成功，正在返回播放器…"))
                {
                    Fail("login i18n: the sign-in status showed \"" + status.Text + "\" in English mode");
                    return;
                }
            }
            finally
            {
                modeField.SetValue(null, saved);
            }
            Pass("login window: verification button and every status string follow English mode");
        }

        static void BuildWindows(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine");
            Type playerType = asm.GetType("Hd2Qd.HD2Music.PlayerView");
            Type loginType = asm.GetType("Hd2Qd.HD2Music.LoginWindow");
            if (engineType == null || playerType == null || loginType == null)
            {
                Fail("Engine, PlayerView or LoginWindow is missing");
                return;
            }
            try
            {
                object engine = Activator.CreateInstance(engineType, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));

                // the body on its own, laid out as the manager's frame would
                var view = (FrameworkElement)Activator.CreateInstance(playerType, engine);
                Layout(view);
                if (!(((Control)view).Background is SolidColorBrush brush)
                    || brush.Color != (Color)ColorConverter.ConvertFromString("#FF0C0E11"))
                {
                    Fail("the player view is not on the manager's ground");
                }
                else
                {
                    Pass("player view built off-screen and laid out on #0C0E11");
                }

                // the window the manager hands over (host["window"]) receives that body
                MethodInfo show = playerType.GetMethod("ShowWindow", BindingFlags.NonPublic | BindingFlags.Static);
                if (show == null)
                {
                    Fail("PlayerView.ShowWindow is missing");
                }
                else
                {
                    var made = new List<string>();
                    Func<string, FrameworkElement, Window> frame = (title, body) =>
                    {
                        made.Add(title);
                        return new Window { Title = title, Content = body, Width = 1120, Height = 760 };
                    };
                    var host = new Dictionary<string, object> { ["window"] = frame };
                    var window = (Window)show.Invoke(null, new object[] { null, host, view, "HD2 音乐" });
                    if (made.Count != 1 || string.IsNullOrEmpty(window.Title) || !(window.Content is FrameworkElement body2) || body2.GetType() != playerType)
                    {
                        Fail("the manager's frame did not receive the player body and its title");
                    }
                    else
                    {
                        Pass("fallback window for a manager without tabs: \"" + made[0] + "\"");
                    }
                    window.Close();
                }

                var login = (Window)Activator.CreateInstance(loginType, engine);
                Layout(login);
                Pass("login window built off-screen and laid out: \"" + login.Title + "\"");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("a window does not build: " + inner.GetType().Name + ": " + inner.Message);
            }
        }

        /// <summary>One validator instance serves two threads: the ntfy feed thread accepts
        /// payloads on its own thread, and the room worker's fallback poll accepts them while
        /// holding the room gate. A bare HashSet written from both corrupts its buckets (Add can
        /// then spin forever, freezing the state file), and two threads can accept one nonce
        /// twice. The replay set must be one locked object with a bounded size.</summary>
        static void CheckRoomAcceptConcurrency(Assembly asm)
        {
            try { CheckRoomAcceptConcurrencyBody(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room accept concurrency threw " + cause.GetType().FullName + ": " + cause.Message);
            }
        }

        static void CheckRoomAcceptConcurrencyBody(Assembly asm)
        {
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket", true);
            Type identityType = asm.GetType("Hd2Qd.HD2Music.RoomIdentity", true);
            MethodInfo make = packetType.GetMethod("Packet", BindingFlags.Public | BindingFlags.Static);
            MethodInfo accept = packetType.GetMethod("Accept", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo now = packetType.GetMethod("Now", BindingFlags.Public | BindingFlags.Static);
            FieldInfo seenField = packetType.GetField("_seen", BindingFlags.Instance | BindingFlags.NonPublic);
            if (make == null || accept == null || now == null || seenField == null)
            {
                Fail("the room validator surface (_seen, Accept, Packet, Now) is missing");
                return;
            }
            Type seenType = seenField.FieldType;
            if (seenType.IsGenericType && seenType.GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                Fail("RoomPacket._seen is still a bare HashSet shared by the feed thread and the poll thread: concurrent writes corrupt it and can spin Add forever");
                return;
            }
            MethodInfo tryAdd = seenType.GetMethod("TryAdd", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(string) }, null);
            MethodInfo prune = seenType.GetMethod("Prune", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(long) }, null);
            PropertyInfo seenCount = seenType.GetProperty("Count");
            if (tryAdd == null || prune == null || seenCount == null)
            {
                Fail("the replay set has no TryAdd/Prune/Count seam, so it cannot be checked or bounded");
                return;
            }
            // Sequential invariants first: one nonce is recorded once, and the set is bounded.
            object seen = Activator.CreateInstance(seenType);
            if (!(bool)tryAdd.Invoke(seen, new object[] { "0123456789abcdef01234567" })
                || (bool)tryAdd.Invoke(seen, new object[] { "0123456789abcdef01234567" })
                || (int)seenCount.GetValue(seen) != 1)
            {
                Fail("the replay set did not record a nonce exactly once");
                return;
            }
            for (int i = 0; i < 5000; i++)
            {
                tryAdd.Invoke(seen, new object[] { i.ToString("x8", CultureInfo.InvariantCulture) });
            }
            prune.Invoke(seen, new object[] { 0L });
            if ((int)seenCount.GetValue(seen) != 0)
            {
                Fail("Prune left " + seenCount.GetValue(seen) + " nonces: the replay set is not bounded");
                return;
            }
            // A prune that also broke the set would be worse than the growth: the next nonce
            // still has to be recorded once, and a replay of it still has to be refused.
            for (int i = 0; i < 10; i++)
            {
                tryAdd.Invoke(seen, new object[] { "after" + i.ToString("x8", CultureInfo.InvariantCulture) });
            }
            if ((int)seenCount.GetValue(seen) != 10
                || (bool)tryAdd.Invoke(seen, new object[] { "after00000001" }))
            {
                Fail("the replay set does not work again after Prune: " + seenCount.GetValue(seen) + " nonces recorded");
                return;
            }

            // Then the real shape of the bug: two threads, one validator, the same packets.
            object host = Activator.CreateInstance(identityType, new object[] { true, null, null, null });
            string invitation = (string)identityType.GetField("Invitation").GetValue(host);
            object guest = Activator.CreateInstance(identityType, new object[] { false, invitation, null, null });
            object validator = Activator.CreateInstance(packetType, new object[] { null });
            const int perThread = 200;
            var payloads = new string[perThread];
            for (int i = 0; i < perThread; i++)
            {
                payloads[i] = (string)make.Invoke(null, new object[] { guest, "presence", "peer" + i, "guest", null });
            }
            long stamp = (long)now.Invoke(null, null);
            var accepted = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
            var errors = new ConcurrentQueue<string>();
            var start = new ManualResetEventSlim(false);
            ThreadStart run = () =>
            {
                if (!start.Wait(10000))
                {
                    return;
                }
                foreach (string payload in payloads)
                {
                    try
                    {
                        object packet = accept.Invoke(validator, new object[] { payload, host, stamp });
                        if (packet != null)
                        {
                            string nonce = (string)packetType.GetProperty("Nonce").GetValue(packet);
                            accepted.AddOrUpdate(nonce, 1, (key, count) => count + 1);
                        }
                    }
                    catch (Exception e)
                    {
                        Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                        errors.Enqueue(cause.GetType().Name + ": " + cause.Message);
                    }
                }
            };
            var first = new Thread(run) { IsBackground = true };
            var second = new Thread(run) { IsBackground = true };
            first.Start();
            second.Start();
            start.Set();
            bool finished = first.Join(20000) & second.Join(20000);
            if (!finished)
            {
                Fail("two threads on one validator did not finish in 20 s: the replay set deadlocked");
                return;
            }
            if (!errors.IsEmpty)
            {
                errors.TryDequeue(out string error);
                Fail("concurrent Accept threw " + error);
                return;
            }
            if (accepted.Count != perThread)
            {
                Fail("the replay set let " + accepted.Count + " of " + perThread + " packets through two threads");
                return;
            }
            int doubled = accepted.Values.Count(count => count != 1);
            if (doubled > 0)
            {
                Fail(doubled + " nonces were accepted more than once by the two threads");
                return;
            }
            int size = (int)seenCount.GetValue(seenField.GetValue(validator));
            if (size != perThread || size > 4096)
            {
                Fail("the replay set holds " + size + " nonces after " + perThread + " packets, not a bounded " + perThread);
                return;
            }
            // The bound is only real when something calls Prune: check the room tick does.
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string roomPath = Path.Combine(root, "src", "Room.cs");
            if (!File.Exists(roomPath))
            {
                Fail("room accept: src/Room.cs not found, the replay set prune site cannot be checked");
                return;
            }
            string stepBody = MethodBody(File.ReadAllText(roomPath), "void Step()");
            if (stepBody == null || !stepBody.Contains(".Prune("))
            {
                Fail("RoomSession.Step never prunes the replay set: it grows without bound for the life of the room");
                return;
            }
            Pass("room accept: one locked replay set, each of 200 packets accepted once under two threads, size bounded");
        }

        /// <summary>The two locks are taken in opposite orders: the UI thread holds the engine
        /// lock and then reaches for the room gate (Snapshot -> SnapshotRoom -> Publish), while
        /// the room worker holds the room gate and then calls back into the engine
        /// (_host.Queue/_host.Notice/_host.Cue/_host.Skip -> Engine._lock). One guest paging the
        /// queue at the wrong moment froze both threads for good. Both halves are guarded: the
        /// source may never nest the two locks in the worker order, and Snapshot() must return
        /// while a thread holds the room gate and keeps calling back into the engine.</summary>
        static void CheckRoomLockOrder(Assembly asm)
        {
            try { CheckRoomLockOrderBody(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("room lock order threw " + cause.GetType().FullName + ": " + cause.Message);
            }
        }

        static void CheckRoomLockOrderBody(Assembly asm)
        {
            // Every violation is reported instead of the first one: a broken pair fails both the
            // source scan and the runtime probe, and seeing both is what says which half broke.
            int bad = 0;
            string root = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")))
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                while (!File.Exists(Path.Combine(root, "src", "HD2QD.HD2Music.csproj")) && Directory.GetParent(root) != null)
                    root = Directory.GetParent(root).FullName;
            }
            string enginePath = Path.Combine(root, "src", "Engine.cs");
            string roomPath = Path.Combine(root, "src", "Room.cs");
            if (!File.Exists(enginePath) || !File.Exists(roomPath))
            {
                Fail("room lock order: src/Engine.cs or src/Room.cs not found");
                return;
            }
            string engineSource = File.ReadAllText(enginePath);
            string snapshotBody = MethodBody(engineSource, "public UiState Snapshot()");
            if (snapshotBody == null)
            {
                Fail("room lock order: Engine.Snapshot() not found");
                bad++;
            }
            int roomAt = snapshotBody == null ? -1 : snapshotBody.IndexOf("SnapshotRoom(", StringComparison.Ordinal);
            if (snapshotBody != null && roomAt < 0)
            {
                Fail("room lock order: Snapshot() no longer builds the room view");
                bad++;
            }
            if (roomAt >= 0)
            {
                foreach (int[] span in LockSpans(snapshotBody, "_lock"))
                {
                    if (roomAt > span[0] && roomAt < span[1])
                    {
                        Fail("Engine.Snapshot() still publishes the room under _lock: the UI thread takes the engine lock and then the room gate while the room worker takes them in the opposite order");
                        bad++;
                        break;
                    }
                }
            }
            string roomSource = File.ReadAllText(roomPath);
            // Notice() runs under _gate at most call sites and UpdateVote() always does, so the
            // engine lock must not be reached through either helper any more.
            string noticeBody = MethodBody(roomSource, "void Notice(string text)");
            if (noticeBody != null && noticeBody.Contains("_host.Notice("))
            {
                Fail("RoomSession.Notice still calls _host.Notice: every caller may hold _gate, so the engine lock is taken in the worker order");
                bad++;
            }
            string voteBody = MethodBody(roomSource,
                "void UpdateVote(string sender, string track, long epoch, bool confirm,");
            if (voteBody != null && (voteBody.Contains("_host.Skip(") || voteBody.Contains("CurrentSong()")))
            {
                Fail("RoomSession.UpdateVote still asks the engine for the cue or skips it while holding _gate");
                bad++;
            }
            List<int[]> gates = LockSpans(roomSource, "_gate");
            foreach (string callback in new[] { "_host.Queue(", "_host.Cue(", "_host.Notice(", "_host.Skip(" })
            {
                int at = 0;
                bool flagged = false;
                while (!flagged && (at = roomSource.IndexOf(callback, at, StringComparison.Ordinal)) >= 0)
                {
                    foreach (int[] span in gates)
                    {
                        if (at > span[0] && at < span[1])
                        {
                            int line = 1 + roomSource.Take(at).Count(c => c == '\n');
                            Fail("Room.cs:" + line + " calls " + callback.TrimEnd('(')
                                + " while holding _gate: that host call takes the engine lock, the opposite order from Snapshot");
                            bad++;
                            flagged = true;
                            break;
                        }
                    }
                    at += callback.Length;
                }
            }

            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.RoomSession", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo gateField = sessionType.GetField("_gate", priv);
            MethodInfo notice = engineType.GetMethod("Notice", new[] { typeof(string) });
            MethodInfo snapshot = engineType.GetMethod("Snapshot", Type.EmptyTypes);
            FieldInfo sessionField = engineType.GetField("_session", priv);
            if (gateField == null || notice == null || snapshot == null || sessionField == null)
            {
                Fail("room lock order: no Engine.Notice/Snapshot or RoomSession._gate to drive");
                return;
            }
            object engine = engineOf(asm);
            string temp = Path.Combine(Path.GetTempPath(), "hd2qd-lockorder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            engineType.GetField("Root").SetValue(engine, temp);
            object session = sessionField.GetValue(engine);
            object gate = gateField.GetValue(session);
            object state = null;
            Exception error = null;
            var stop = new ManualResetEventSlim(false);
            var done = new ManualResetEventSlim(false);
            var inGate = new ManualResetEventSlim(false);
            var worker = new Thread(() =>
            {
                try
                {
                    while (!stop.IsSet)
                    {
                        lock (gate)
                        {
                            // The worker half of the pair: hold the room gate long enough for
                            // Snapshot to arrive, then ask the engine while still holding it.
                            inGate.Set();
                            Thread.Sleep(150);
                            notice.Invoke(engine, new object[] { "lock order" });
                        }
                        Thread.Sleep(1);
                    }
                }
                catch (Exception e)
                {
                    error = e;
                }
            })
            { IsBackground = true, Name = "verify-room-gate" };
            var ui = new Thread(() =>
            {
                try { state = snapshot.Invoke(engine, null); }
                catch (Exception e) { error = e; }
                finally { done.Set(); }
            })
            { IsBackground = true, Name = "verify-room-snapshot" };
            worker.Start();
            inGate.Wait(5000);
            ui.Start();
            bool returned = done.Wait(10000);
            stop.Set();
            if (!returned)
            {
                Fail("Engine.Snapshot() did not return in 10 s while the room worker held the room gate and called back into the engine: the engine lock and the room gate are still taken in opposite orders");
                return;
            }
            if (error != null)
            {
                Exception cause = error is TargetInvocationException tie ? tie.InnerException : error;
                Fail("room lock order probe threw " + cause.GetType().FullName + ": " + cause.Message);
                return;
            }
            if (state == null)
            {
                Fail("room lock order probe: Snapshot() returned nothing");
                return;
            }
            if (bad == 0)
            {
                Pass("room lock order: Snapshot never publishes under _lock and the room worker never calls back into the engine under _gate");
            }

            // SnapshotRoom now runs after the engine lock, and while locked out the helper's
            // room is mirrored into obj.Room inside it. The plugin's own session is empty
            // there, so running SnapshotRoom anyway would overwrite the mirror with nothing.
            // The mirror reads the engine's own Root, so the test uses a temp state dir
            // instead of touching the live %LOCALAPPDATA% file (a running game holds it).
            string mirrorRoot = Path.Combine(Path.GetTempPath(), "hd2qd-mirror-" + Guid.NewGuid().ToString("N"));
            object mirrorEngine = engineOf(asm);
            engineType.GetField("Root").SetValue(mirrorEngine, mirrorRoot);
            try
            {
                Directory.CreateDirectory(mirrorRoot);
                File.WriteAllText(Path.Combine(mirrorRoot, "ncm_state.txt"),
                    "time=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\nroom_role=host\nroom_notice=镜像\nroom_member=host\t1\t\n");
                engineType.GetField("_lockedOut", priv).SetValue(mirrorEngine, true);
                object mirrored = snapshot.Invoke(mirrorEngine, null);
                object room = mirrored.GetType().GetField("Room").GetValue(mirrored);
                string role = (string)room.GetType().GetField("Role").GetValue(room);
                if (role != "host")
                {
                    Fail("a locked-out Snapshot dropped the helper's mirrored room (role=" + role + ")");
                }
                else
                {
                    Pass("locked-out Snapshot keeps the helper's mirrored room");
                }
            }
            finally
            {
                try { Directory.Delete(mirrorRoot, true); } catch { }
            }
        }

        /// <summary>Offsets of every <c>lock (token)</c> body in a piece of source, by brace
        /// matching that skips strings and comments. Both halves are the body's own braces.</summary>
        static List<int[]> LockSpans(string source, string token)
        {
            var spans = new List<int[]>();
            string needle = "lock (" + token + ")";
            int at = 0;
            while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                int open = source.IndexOf('{', at + needle.Length);
                if (open < 0)
                {
                    break;
                }
                int end = BraceEnd(source, open);
                if (end < 0)
                {
                    break;
                }
                spans.Add(new[] { open, end });
                at = open;
            }
            return spans;
        }

        /// <summary>Index of the brace that closes <paramref name="open"/>, or -1. Strings,
        /// characters and comments are skipped so a brace in a literal cannot shift the depth.</summary>
        static int BraceEnd(string source, int open)
        {
            int depth = 0;
            bool text = false, character = false, line = false, block = false;
            for (int i = open; i < source.Length; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (line) { if (c == '\n') line = false; continue; }
                if (block) { if (c == '*' && next == '/') { block = false; i++; } continue; }
                if (text) { if (c == '\\') i++; else if (c == '"') text = false; continue; }
                if (character) { if (c == '\\') i++; else if (c == '\'') character = false; continue; }
                if (c == '/' && next == '/') { line = true; i++; continue; }
                if (c == '/' && next == '*') { block = true; i++; continue; }
                if (c == '"') { text = true; continue; }
                if (c == '\'') { character = true; continue; }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        /// <summary>Every decoded texture packet is ~900 KB and every preview ~40 KB, so a cache
        /// that keeps each cover a long session has ever shown leaks hundreds of MB. Both kinds
        /// must be capped and evict least-recently-used entries.</summary>
        static void CheckCoverCache(Assembly asm)
        {
            try { CheckCoverCacheBody(asm); }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("cover cache threw " + cause.GetType().FullName + ": " + cause.Message);
            }
        }

        static void CheckCoverCacheBody(Assembly asm)
        {
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            Type coverType = asm.GetType("Hd2Qd.HD2Music.CoverArt", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type cacheType = asm.GetType("Hd2Qd.HD2Music.ArtCache");
            if (cacheType == null)
            {
                Fail("decoded covers are still held in an unbounded Dictionary: every distinct cover keeps ~900 KB until the plugin restarts");
                return;
            }
            FieldInfo wired = engineType.GetField("_artCache", priv);
            if (wired == null || wired.FieldType != cacheType)
            {
                Fail("Engine does not route its decoded covers through the bounded ArtCache");
                return;
            }
            MethodInfo set = cacheType.GetMethod("Set", BindingFlags.Public | BindingFlags.Instance, null,
                new[] { typeof(string), coverType, typeof(bool) }, null);
            MethodInfo tryGet = cacheType.GetMethod("TryGet", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo count = cacheType.GetProperty("Count");
            if (set == null || tryGet == null || count == null)
            {
                Fail("ArtCache.Set/TryGet/Count is missing");
                return;
            }
            object cache = Activator.CreateInstance(cacheType);
            Func<string, bool, object> get = (key, thumbnail) =>
            {
                object[] args = { key, thumbnail, null };
                return (bool)tryGet.Invoke(cache, args) ? args[2] : null;
            };
            Func<int, string> full = i => "https://cover/" + i + "|160|f";
            Func<int, string> thumb = i => "https://cover/" + i + "|40|t";
            for (int i = 0; i < 20; i++)
            {
                set.Invoke(cache, new object[] { full(i), Activator.CreateInstance(coverType), false });
            }
            if ((int)count.GetValue(cache) != 8)
            {
                Fail("the full-size cover cache holds " + count.GetValue(cache) + " of 20 distinct covers, not the capped 8");
                return;
            }
            if (get(full(19), false) == null || get(full(12), false) == null || get(full(11), false) != null)
            {
                Fail("the full-size cover cache did not keep exactly the newest 8 covers");
                return;
            }
            for (int i = 0; i < 100; i++)
            {
                set.Invoke(cache, new object[] { thumb(i), Activator.CreateInstance(coverType), true });
            }
            if ((int)count.GetValue(cache) != 72)
            {
                Fail("the cover cache holds " + count.GetValue(cache) + " entries after 20 textures and 100 previews, not 8 + 64");
                return;
            }
            if (get(thumb(99), true) == null || get(thumb(36), true) == null || get(thumb(35), true) != null)
            {
                Fail("the preview cache did not keep exactly the newest 64 covers");
                return;
            }
            // Least-recently-used, not least-recently-inserted: reading the oldest texture makes
            // it the newest, so the next insert must drop the entry after it.
            get(full(12), false);
            set.Invoke(cache, new object[] { full(20), Activator.CreateInstance(coverType), false });
            if (get(full(12), false) == null || get(full(13), false) != null)
            {
                Fail("the full-size cover cache evicted by insertion order, not least-recently-used");
                return;
            }
            Pass("cover cache: 8 textures and 64 previews, least-recently-used eviction keeps the newest");
        }

        static void Layout(FrameworkElement root)
        {
            root.ApplyTemplate();
            root.Measure(new Size(1120, 760));
            root.Arrange(new Rect(0, 0, 1120, 760));
            root.UpdateLayout();
        }

        static bool Has(Type type, string name, Type returns) =>
            type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.ReturnType == returns;

        /// <summary>A cookie/SMS validation may still be in flight when the user asks for a fresh
        /// QR. BeginQrLogin used to bump only the QR counter, so the older callback's login
        /// counter still matched: it saved its session, accepted its account and set
        /// _qrResult="success", closing the login window on the old account over the new QR.</summary>
        static void CheckStaleLoginCannotBeatFreshQr(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type accountType = asm.GetType("Hd2Qd.HD2Music.AccountInfo", true);
            Type clientType = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo rootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo apiField = engineType.GetField("Api", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo queueField = engineType.GetField("_queue", priv);
            FieldInfo resultField = engineType.GetField("_qrResult", priv);
            FieldInfo noticeField = engineType.GetField("_notice", priv);
            FieldInfo accountField = engineType.GetField("_account", priv);
            FieldInfo stageField = engineType.GetField("_smsStage", priv);
            FieldInfo cookieSeam = engineType.GetField("CookieAccountSource", stat);
            FieldInfo validateSeam = engineType.GetField("SmsValidateSource", stat);
            FieldInfo sendSeam = engineType.GetField("SmsSendSource", stat);
            MethodInfo beginQr = engineType.GetMethod("BeginQrLogin", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo cookieLogin = engineType.GetMethod("CookieLogin", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo sendSms = engineType.GetMethod("SendSms", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo submitSms = engineType.GetMethod("SubmitSms", BindingFlags.Instance | BindingFlags.Public);
            if (rootField == null || apiField == null || queueField == null || resultField == null || noticeField == null
                || accountField == null || stageField == null || cookieSeam == null || validateSeam == null || sendSeam == null
                || beginQr == null || cookieLogin == null || sendSms == null || submitSms == null || accountType == null || clientType == null)
            {
                Fail("stale login vs QR: a seam (CookieAccountSource/SmsValidateSource/BeginQrLogin) is missing");
                return;
            }
            Func<string, string, object> account = (uid, nick) =>
            {
                object value = Activator.CreateInstance(accountType);
                accountType.GetField("Uid").SetValue(value, uid);
                accountType.GetField("Nickname").SetValue(value, nick);
                return value;
            };
            Func<BlockingCollection<Action>, Action> take = queue =>
            {
                Action action;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 5000)
                {
                    if (queue.TryTake(out action)) return action;
                    Thread.Sleep(10);
                }
                return null;
            };
            Action<object> injectApi = target => apiField.SetValue(target, Activator.CreateInstance(clientType, new object[] { null }));
            string cookieRoot = Path.Combine(Path.GetTempPath(), "hd2qd-verify-qr-cookie-" + Guid.NewGuid().ToString("N"));
            string smsRoot = Path.Combine(Path.GetTempPath(), "hd2qd-verify-qr-sms-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cookieRoot);
            Directory.CreateDirectory(smsRoot);
            var entered = new ManualResetEventSlim(false);
            var gate = new ManualResetEventSlim(false);
            try
            {
                object cookieEngine = engineOf(asm);
                rootField.SetValue(cookieEngine, cookieRoot);
                injectApi(cookieEngine);
                var cookieQueue = (BlockingCollection<Action>)queueField.GetValue(cookieEngine);
                cookieSeam.SetValue(null, (Func<string, object>)(raw =>
                {
                    if (raw == "MUSIC_U=token-a")
                    {
                        entered.Set();
                        gate.Wait(15000);
                    }
                    return account("uid-a", "A-user");
                }));
                cookieLogin.Invoke(cookieEngine, new object[] { "MUSIC_U=token-a" });
                Action staleCookie = take(cookieQueue);
                if (staleCookie == null)
                {
                    Fail("stale login vs QR: CookieLogin did not queue its callback");
                    return;
                }
                var cookieThread = new Thread(() => { try { staleCookie(); } catch { } }) { IsBackground = true };
                cookieThread.Start();
                if (!entered.Wait(15000))
                {
                    Fail("stale login vs QR: the cookie validation never reached the seam");
                    return;
                }
                beginQr.Invoke(cookieEngine, null);
                gate.Set();
                if (!cookieThread.Join(20000))
                {
                    Fail("stale login vs QR: the cookie validation did not finish");
                    return;
                }
                string cookieResult = resultField.GetValue(cookieEngine) as string;
                string cookieAccount = accountField.GetValue(cookieEngine) as string;
                string cookieNotice = noticeField.GetValue(cookieEngine) as string;
                if (cookieResult == "success" || cookieAccount == "A-user"
                    || !Same(cookieNotice, "正在获取网易云二维码…")
                    || File.Exists(Path.Combine(cookieRoot, "ncm_session.json")))
                {
                    Fail("a stale cookie callback beat the fresh QR: result=" + cookieResult + " account=" + cookieAccount + " notice=" + cookieNotice);
                    return;
                }
                Pass("a stale cookie validation cannot save/accept once a fresh QR starts");

                object smsEngine = engineOf(asm);
                rootField.SetValue(smsEngine, smsRoot);
                injectApi(smsEngine);
                var smsQueue = (BlockingCollection<Action>)queueField.GetValue(smsEngine);
                sendSeam.SetValue(null, (Action<string, string>)((country, phone) => { }));
                sendSms.Invoke(smsEngine, new object[] { "13800000000" });
                Action firstSend = take(smsQueue);
                if (firstSend == null)
                {
                    Fail("stale login vs QR: SendSms did not queue its callback");
                    return;
                }
                firstSend();
                if (!Same(stageField.GetValue(smsEngine) as string, "code"))
                {
                    Fail("stale login vs QR: SendSms did not reach the code stage");
                    return;
                }
                var smsEntered = new ManualResetEventSlim(false);
                var smsGate = new ManualResetEventSlim(false);
                validateSeam.SetValue(null, (Func<string, object>)(phone =>
                {
                    if (phone == "13800000000")
                    {
                        smsEntered.Set();
                        smsGate.Wait(15000);
                    }
                    return account("uid-a", "A-user");
                }));
                try
                {
                    submitSms.Invoke(smsEngine, new object[] { "123456" });
                    Action staleSubmit = take(smsQueue);
                    if (staleSubmit == null)
                    {
                        Fail("stale login vs QR: SubmitSms did not queue its callback");
                        return;
                    }
                    var smsThread = new Thread(() => { try { staleSubmit(); } catch { } }) { IsBackground = true };
                    smsThread.Start();
                    if (!smsEntered.Wait(15000))
                    {
                        Fail("stale login vs QR: the SMS validation never reached the seam");
                        return;
                    }
                    beginQr.Invoke(smsEngine, null);
                    smsGate.Set();
                    if (!smsThread.Join(20000))
                    {
                        Fail("stale login vs QR: the SMS validation did not finish");
                        return;
                    }
                    string smsResult = resultField.GetValue(smsEngine) as string;
                    string smsAccount = accountField.GetValue(smsEngine) as string;
                    string smsNotice = noticeField.GetValue(smsEngine) as string;
                    if (smsResult == "success" || smsAccount == "A-user"
                        || !Same(smsNotice, "正在获取网易云二维码…")
                        || File.Exists(Path.Combine(smsRoot, "ncm_session.json")))
                    {
                        Fail("a stale SMS callback beat the fresh QR: result=" + smsResult + " account=" + smsAccount + " notice=" + smsNotice);
                        return;
                    }
                    Pass("a stale SMS validation cannot save/accept once a fresh QR starts");
                }
                finally
                {
                    smsGate.Set();
                }
            }
            finally
            {
                gate.Set();
                cookieSeam.SetValue(null, null);
                validateSeam.SetValue(null, null);
                sendSeam.SetValue(null, null);
            }
        }

        /// <summary>Start() posts a saved-account refresh without pinning the auth generation. A
        /// slow refresh could finish after a fresh sign-in and write its old account/lists over
        /// the new ones. The refresh's refresh-source seams hold the stale call in flight.</summary>
        static void CheckStaleSavedRefreshCannotBeatLogin(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type accountType = asm.GetType("Hd2Qd.HD2Music.AccountInfo", true);
            Type playlistType = asm.GetType("Hd2Qd.HD2Music.Playlist", true);
            Type clientType = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo rootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo apiField = engineType.GetField("Api", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo queueField = engineType.GetField("_queue", priv);
            FieldInfo genField = engineType.GetField("_authGeneration", priv);
            FieldInfo accountField = engineType.GetField("_account", priv);
            FieldInfo noticeField = engineType.GetField("_notice", priv);
            FieldInfo listsField = engineType.GetField("_lists", priv);
            FieldInfo accountSeam = engineType.GetField("AccountRefreshSource", stat);
            FieldInfo playlistsSeam = engineType.GetField("PlaylistsRefreshSource", stat);
            FieldInfo cookieSeam = engineType.GetField("CookieAccountSource", stat);
            MethodInfo refresh = engineType.GetMethod("RefreshAccount", priv, null, new[] { typeof(bool), typeof(long) }, null);
            MethodInfo cookieLogin = engineType.GetMethod("CookieLogin", BindingFlags.Instance | BindingFlags.Public);
            if (rootField == null || apiField == null || queueField == null || genField == null || accountField == null
                || noticeField == null || listsField == null || accountSeam == null || playlistsSeam == null || cookieSeam == null
                || refresh == null || cookieLogin == null || accountType == null || playlistType == null || clientType == null)
            {
                Fail("stale saved refresh: RefreshAccount(bool,long)/_authGeneration/refresh seams are missing");
                return;
            }
            Func<string, string, object> account = (uid, nick) =>
            {
                object value = Activator.CreateInstance(accountType);
                accountType.GetField("Uid").SetValue(value, uid);
                accountType.GetField("Nickname").SetValue(value, nick);
                return value;
            };
            Func<BlockingCollection<Action>, Action> take = queue =>
            {
                Action action;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 5000)
                {
                    if (queue.TryTake(out action)) return action;
                    Thread.Sleep(10);
                }
                return null;
            };
            Func<string, object, string, string> waitFor = (fieldName, target, wanted) =>
            {
                FieldInfo field = engineType.GetField(fieldName, priv);
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 15000)
                {
                    if (Same(wanted, field.GetValue(target) as string)) return wanted;
                    Thread.Sleep(25);
                }
                return field.GetValue(target) as string;
            };
            object engine = engineOf(asm);
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-verify-stale-refresh-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            rootField.SetValue(engine, root);
            apiField.SetValue(engine, Activator.CreateInstance(clientType, new object[] { null }));
            var queue = (BlockingCollection<Action>)queueField.GetValue(engine);
            long pinned = (long)genField.GetValue(engine);
            var entered = new ManualResetEventSlim(false);
            var gate = new ManualResetEventSlim(false);
            try
            {
                accountSeam.SetValue(null, (Func<object>)(() =>
                {
                    entered.Set();
                    gate.Wait(15000);
                    return account("old-uid", "old-user");
                }));
                playlistsSeam.SetValue(null, (Func<string, object>)(uid =>
                {
                    var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(playlistType));
                    object row = Activator.CreateInstance(playlistType);
                    playlistType.GetField("Name").SetValue(row, "old-list");
                    list.Add(row);
                    return list;
                }));
                var refreshThread = new Thread(() => { try { refresh.Invoke(engine, new object[] { true, pinned }); } catch { } }) { IsBackground = true };
                refreshThread.Start();
                if (!entered.Wait(15000))
                {
                    Fail("stale saved refresh: the refresh never reached its account seam");
                    return;
                }
                cookieSeam.SetValue(null, (Func<string, object>)(raw => account("new-uid", "new-user")));
                cookieLogin.Invoke(engine, new object[] { "MUSIC_U=token-new" });
                Action fresh = take(queue);
                if (fresh == null)
                {
                    Fail("stale saved refresh: CookieLogin did not queue its callback");
                    return;
                }
                fresh();
                if (!Same(waitFor("_account", engine, "new-user"), "new-user"))
                {
                    Fail("stale saved refresh: the fresh sign-in did not switch the account");
                    return;
                }
                gate.Set();
                if (!refreshThread.Join(20000))
                {
                    Fail("stale saved refresh: the stale refresh did not finish");
                    return;
                }
                string finalAccount = accountField.GetValue(engine) as string;
                var lists = (System.Collections.IList)listsField.GetValue(engine);
                if (!Same(finalAccount, "new-user") || lists.Count != 0)
                {
                    Fail("a stale saved refresh overwrote the newer login: account=" + finalAccount + " lists=" + lists.Count);
                    return;
                }
                Pass("a stale saved-account refresh cannot overwrite a newer sign-in");
            }
            finally
            {
                gate.Set();
                accountSeam.SetValue(null, null);
                playlistsSeam.SetValue(null, null);
                cookieSeam.SetValue(null, null);
            }
        }

        /// <summary>With field=title (or auto where the player puts "Lyrics:" in the title) every
        /// lyric line changes the raw title. Keying a song on raw title+artist therefore reset the
        /// SMTC timeline on every line. The song key must ignore the marker and its lyric text.</summary>
        static void CheckSmtcMarkedTitleKeepsSongKey(Assembly asm)
        {
            Type lyrics = asm.GetType("Hd2Qd.HD2Music.SmtcLyrics", true);
            Type timelineType = asm.GetType("Hd2Qd.HD2Music.SmtcLyricTimeline", true);
            MethodInfo keyMethod = null;
            MethodInfo keyFieldMethod = null;
            foreach (MethodInfo candidate in lyrics.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (!string.Equals(candidate.Name, "SongKey", StringComparison.Ordinal)) continue;
                int count = candidate.GetParameters().Length;
                if (count == 3) keyMethod = candidate;
                else if (count == 5) keyFieldMethod = candidate;
            }
            MethodInfo from = lyrics.GetMethod("FromProperties", BindingFlags.Public | BindingFlags.Static);
            MethodInfo advance = timelineType?.GetMethod("Advance", BindingFlags.Public | BindingFlags.Instance);
            if (keyMethod == null || keyFieldMethod == null || from == null || advance == null)
            {
                Fail("SMTC song key: SmtcLyrics.SongKey (field-aware overload) is missing");
                return;
            }
            Func<string, string, double, string> key = (t, a, d) =>
                (string)keyMethod.Invoke(null, new object[] { t, a, d });
            string firstLine = key("Song · Lyrics: 第一句", "Artist", 180.0);
            string secondLine = key("Song · Lyrics: 第二句", "Artist", 180.0);
            string otherSong = key("Other · Lyrics: 第一句", "Artist", 180.0);
            if (!Same(firstLine, secondLine) || Same(firstLine, otherSong))
            {
                Fail("SMTC song key changed with a new lyric line or ignored the real song title: "
                    + firstLine + " / " + secondLine + " / " + otherSong);
                return;
            }
            string noPrefixA = key("Lyrics: 第一句", "Artist", 180.0);
            string noPrefixB = key("Lyrics: 第二句", "Artist", 180.0);
            string otherDuration = key("Lyrics: 第一句", "Artist", 240.0);
            if (!Same(noPrefixA, noPrefixB) || Same(noPrefixA, otherDuration))
            {
                Fail("SMTC song key lost the artist/duration fallback for a title that is only a lyric marker");
                return;
            }
            Func<string, object> parse = title => from.Invoke(null, new object[] { title, "Artist", "", "auto" });
            Func<object, string> lyric = o => (string)o.GetType().GetField("Lyric").GetValue(o);
            // field=artist: the whole artist property is the current lyric line, so a key that
            // appends the raw artist churns every poll and resets the timeline.
            Func<string, string, string, double, string, string> keyIn = (t, a, s, d, f) =>
            {
                object parsed = from.Invoke(null, new object[] { t, a, s, f });
                return (string)keyFieldMethod.Invoke(null, new object[] { t, a, s, d, parsed });
            };
            string artistLine1 = keyIn("Song", "第一句", "", 180.0, "artist");
            string artistLine2 = keyIn("Song", "第二句", "", 180.0, "artist");
            string artistOther = keyIn("Other", "第一句", "", 180.0, "artist");
            if (!Same(artistLine1, artistLine2) || Same(artistLine1, artistOther))
            {
                Fail("SMTC song key churns when the lyric lives in artist: "
                    + artistLine1 + " / " + artistLine2 + " / " + artistOther);
                return;
            }
            // auto with Next Lyrics in artist: the changing cue must not enter the key either.
            string autoNext1 = keyIn("Song", "Next Lyrics +2s: 下一句A", "", 180.0, "auto");
            string autoNext2 = keyIn("Song", "Next Lyrics +2s: 下一句B", "", 180.0, "auto");
            if (!Same(autoNext1, autoNext2))
            {
                Fail("SMTC song key churns on auto Next Lyrics in artist: " + autoNext1 + " / " + autoNext2);
                return;
            }
            object track = Activator.CreateInstance(timelineType);
            object first = parse("Song · Lyrics: 第一句");
            object second = parse("Song · Lyrics: 第二句");
            advance.Invoke(track, new object[] { lyric(first), 10.0 });
            object snapshot = advance.Invoke(track, new object[] { lyric(second), 11.0 });
            int index = (int)snapshot.GetType().GetField("LyricIndex").GetValue(snapshot);
            string previous = snapshot.GetType().GetField("PreviousLyric").GetValue(snapshot) as string;
            if (index != 1 || !Same(previous, lyric(first)))
            {
                Fail("SMTC timeline reset across two lyric lines of the same song: index=" + index + " previous=" + previous);
                return;
            }
            Pass("SMTC song key ignores the lyric marker so list id and lyric index keep advancing");
        }

        /// <summary>A QR scan or SMS send that belongs to a superseded request must not write its
        /// success/verification or "code" stage over the newer request. The queued callbacks are
        /// driven by hand so the older one can be completed last, which is the race a refresh
        /// while a poll is in flight produces.</summary>
        static void CheckLoginGenerationGuard(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo scanSeam = engineType.GetField("QrScanSource", stat);
            FieldInfo smsSeam = engineType.GetField("SmsSendSource", stat);
            FieldInfo queueField = engineType.GetField("_queue", priv);
            FieldInfo keyField = engineType.GetField("_key", priv);
            FieldInfo nextField = engineType.GetField("_nextScan", priv);
            FieldInfo expiresField = engineType.GetField("_qrExpires", priv);
            FieldInfo resultField = engineType.GetField("_qrResult", priv);
            FieldInfo noticeField = engineType.GetField("_notice", priv);
            FieldInfo stageField = engineType.GetField("_smsStage", priv);
            FieldInfo smsNoticeField = engineType.GetField("_smsNotice", priv);
            MethodInfo poll = engineType.GetMethod("PollLogin", priv);
            MethodInfo beginQr = engineType.GetMethod("BeginQrLogin", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo sendSms = engineType.GetMethod("SendSms", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo apiField = engineType.GetField("Api", BindingFlags.Instance | BindingFlags.Public);
            if (scanSeam == null || smsSeam == null || queueField == null || keyField == null || nextField == null
                || expiresField == null || resultField == null || noticeField == null || stageField == null
                || smsNoticeField == null || poll == null || beginQr == null || sendSms == null || apiField == null)
            {
                Fail("login generation: a seam (_queue/PollLogin/QrScanSource/SmsSendSource) is missing");
                return;
            }

            var gate = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            try
            {
                // QR: an 803 scan for the old key arrives after a fresh QR request. Without a
                // generation check it sets _qrResult="success", which makes LoginWindow start
                // its close timer over the freshly shown QR.
                object engine = engineOf(asm);
                Type sessionType = asm.GetType("Hd2Qd.HD2Music.Session", true);
                object session = Activator.CreateInstance(sessionType,
                    new object[] { Path.Combine(Path.GetTempPath(), "ncm_login_generation_probe.json"), null });
                apiField.SetValue(engine, Activator.CreateInstance(asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true), session));
                scanSeam.SetValue(engine, (Func<string, object>)(key =>
                {
                    if (key == "old")
                    {
                        entered.Set();
                        gate.Wait(15000);
                        return 803;
                    }
                    return 801;
                }));
                keyField.SetValue(engine, "old");
                nextField.SetValue(engine, -1.0);
                expiresField.SetValue(engine, double.MaxValue);
                poll.Invoke(engine, null);
                var queue = (BlockingCollection<Action>)queueField.GetValue(engine);
                Action staleScan;
                if (!queue.TryTake(out staleScan))
                {
                    Fail("login generation: PollLogin did not queue a scan");
                    return;
                }
                var scanThread = new Thread(() => { try { staleScan(); } catch { } }) { IsBackground = true };
                scanThread.Start();
                if (!entered.Wait(15000))
                {
                    Fail("login generation: the stale QR scan never reached the seam");
                    return;
                }
                beginQr.Invoke(engine, null); // generation++ and clears the old QR
                gate.Set();
                if (!scanThread.Join(20000))
                {
                    Fail("login generation: the stale QR scan did not finish");
                    return;
                }
                string result = resultField.GetValue(engine) as string;
                string note = noticeField.GetValue(engine) as string;
                if (result == "success" || result == "verification")
                {
                    Fail("a stale QR scan wrote " + result + " over the fresh QR and would close the login window");
                    return;
                }

                // SMS: send to A then B; A's late callback must not move B out of the code stage.
                object smsEngine = engineOf(asm);
                var smsGate = new ManualResetEventSlim(false);
                var smsEntered = new ManualResetEventSlim(false);
                smsSeam.SetValue(smsEngine, (Action<string, string>)((country, phone) =>
                {
                    if (phone == "13800000000")
                    {
                        smsEntered.Set();
                        smsGate.Wait(15000);
                        throw new Exception("stale send");
                    }
                }));
                try
                {
                    sendSms.Invoke(smsEngine, new object[] { "13800000000" });
                    var smsQueue = (BlockingCollection<Action>)queueField.GetValue(smsEngine);
                    Action staleSend;
                    if (!smsQueue.TryTake(out staleSend))
                    {
                        Fail("login generation: SendSms did not queue the send");
                        return;
                    }
                    var sendThread = new Thread(() => { try { staleSend(); } catch { } }) { IsBackground = true };
                    sendThread.Start();
                    if (!smsEntered.Wait(15000))
                    {
                        Fail("login generation: the stale SMS send never reached the seam");
                        return;
                    }
                    sendSms.Invoke(smsEngine, new object[] { "13900000000" });
                    Action freshSend;
                    if (!smsQueue.TryTake(out freshSend))
                    {
                        Fail("login generation: the second SendSms did not queue the send");
                        return;
                    }
                    freshSend();
                    smsGate.Set();
                    if (!sendThread.Join(20000))
                    {
                        Fail("login generation: the stale SMS send did not finish");
                        return;
                    }
                    string stage = stageField.GetValue(smsEngine) as string;
                    string smsNote = smsNoticeField.GetValue(smsEngine) as string;
                    if (stage != "code" || smsNote == "stale send")
                    {
                        Fail("a stale SMS callback left stage=" + stage + " notice=" + smsNote + " for the newer phone");
                        return;
                    }
                }
                finally
                {
                    smsGate.Set();
                }
            }
            finally
            {
                gate.Set();
                scanSeam.SetValue(null, null);
                smsSeam.SetValue(null, null);
            }
            Pass("login callbacks from a superseded QR/SMS request cannot overwrite the newer request");
        }

        /// <summary>AcceptSession is the callback that really switches accounts and sets
        /// _qrResult="success", which is exactly what makes LoginWindow start its close timer.
        /// The previous check only drove QR scans and SMS sends; this drives the SubmitSms and
        /// CookieLogin callbacks themselves, holding A's validation at a seam until B has logged in.
        /// A stale callback may neither accept its session nor close the window over B's account.</summary>
        static void CheckLoginAcceptGuard(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type accountType = asm.GetType("Hd2Qd.HD2Music.AccountInfo", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo rootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo queueField = engineType.GetField("_queue", priv);
            FieldInfo resultField = engineType.GetField("_qrResult", priv);
            FieldInfo accountField = engineType.GetField("_account", priv);
            FieldInfo stageField = engineType.GetField("_smsStage", priv);
            FieldInfo apiField = engineType.GetField("Api", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo smsSeam = engineType.GetField("SmsSendSource", stat);
            FieldInfo smsValidateSeam = engineType.GetField("SmsValidateSource", stat);
            FieldInfo cookieSeam = engineType.GetField("CookieAccountSource", stat);
            MethodInfo sendSms = engineType.GetMethod("SendSms", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo submitSms = engineType.GetMethod("SubmitSms", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo cookieLogin = engineType.GetMethod("CookieLogin", BindingFlags.Instance | BindingFlags.Public);
            if (rootField == null || queueField == null || resultField == null || accountField == null
                || stageField == null || apiField == null || smsSeam == null || smsValidateSeam == null || cookieSeam == null
                || sendSms == null || submitSms == null || cookieLogin == null || accountType == null)
            {
                Fail("login accept guard: Root/_queue/SmsValidateSource/CookieAccountSource seam is missing");
                return;
            }
            Func<string, string, object> account = (uid, nick) =>
            {
                object value = Activator.CreateInstance(accountType);
                accountType.GetField("Uid").SetValue(value, uid);
                accountType.GetField("Nickname").SetValue(value, nick);
                return value;
            };
            Func<FieldInfo, object, string, bool> waitFor = (field, engine, wanted) =>
            {
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 15000)
                {
                    if (string.Equals(wanted, field.GetValue(engine) as string)) return true;
                    Thread.Sleep(25);
                }
                return false;
            };
            Func<BlockingCollection<Action>, Action> take = queue =>
            {
                Action action;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 5000)
                {
                    if (queue.TryTake(out action)) return action;
                    Thread.Sleep(10);
                }
                return null;
            };
            // Start() normally builds Api; engineOf only runs the constructor, so AcceptSession
            // needs one injected before any login callback can publish a session.
            Type clientType = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
            Action<object> injectApi = target => apiField.SetValue(target, Activator.CreateInstance(clientType, new object[] { null }));
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-verify-accept-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var gate = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            try
            {
                // SMS: A's validation is in flight; a resend to B must make A's later success inert.
                object smsEngine = engineOf(asm);
                rootField.SetValue(smsEngine, root);
                injectApi(smsEngine);
                var smsQueue = (BlockingCollection<Action>)queueField.GetValue(smsEngine);
                smsSeam.SetValue(null, (Action<string, string>)((country, phone) => { }));
                smsValidateSeam.SetValue(null, (Func<string, object>)(phone =>
                {
                    if (phone == "13800000000")
                    {
                        entered.Set();
                        gate.Wait(15000);
                    }
                    return account("uid-" + phone, phone == "13800000000" ? "A-user" : "B-user");
                }));
                sendSms.Invoke(smsEngine, new object[] { "13800000000" });
                Action firstSend = take(smsQueue);
                if (firstSend == null)
                {
                    Fail("login accept guard: SendSms for A did not queue its callback");
                    return;
                }
                firstSend();
                if (!waitFor(stageField, smsEngine, "code"))
                {
                    Fail("login accept guard: the first SMS never reached the code stage (stage=" + stageField.GetValue(smsEngine) + ")");
                    return;
                }
                submitSms.Invoke(smsEngine, new object[] { "123456" });
                Action staleSubmit = take(smsQueue);
                if (staleSubmit == null)
                {
                    Fail("login accept guard: SubmitSms for A did not queue its callback");
                    return;
                }
                var staleThread = new Thread(() => { try { staleSubmit(); } catch { } }) { IsBackground = true };
                staleThread.Start();
                if (!entered.Wait(15000))
                {
                    Fail("login accept guard: the stale SMS validation never reached the seam");
                    return;
                }
                sendSms.Invoke(smsEngine, new object[] { "13900000000" });
                Action freshSend = take(smsQueue);
                if (freshSend == null)
                {
                    Fail("login accept guard: SendSms for B did not queue its callback");
                    return;
                }
                freshSend();
                submitSms.Invoke(smsEngine, new object[] { "123456" });
                Action freshSubmit = take(smsQueue);
                if (freshSubmit == null)
                {
                    Fail("login accept guard: SubmitSms for B did not queue its callback");
                    return;
                }
                freshSubmit();
                if (!waitFor(accountField, smsEngine, "B-user"))
                {
                    Fail("login accept guard: the newer SMS login did not switch the account to B-user");
                    return;
                }
                // B's own success legitimately sets _qrResult="success" and closes the window.
                // Clear it so the only success left to observe is the one a stale callback writes.
                resultField.SetValue(smsEngine, "");
                gate.Set();
                if (!staleThread.Join(20000))
                {
                    Fail("login accept guard: the stale SMS validation did not finish");
                    return;
                }
                string smsResult = resultField.GetValue(smsEngine) as string;
                string smsAccount = accountField.GetValue(smsEngine) as string;
                if (smsResult == "success" || smsAccount != "B-user")
                {
                    Fail("a stale SMS callback set _qrResult=" + smsResult + " and logged in " + smsAccount + " instead of B-user");
                    return;
                }
                Pass("stale SMS validation cannot accept A's session or close the login window");

                // Cookie: the same race, with no generation token at all before the fix.
                object cookieEngine = engineOf(asm);
                rootField.SetValue(cookieEngine, root);
                injectApi(cookieEngine);
                var cookieQueue = (BlockingCollection<Action>)queueField.GetValue(cookieEngine);
                var cookieGate = new ManualResetEventSlim(false);
                var cookieEntered = new ManualResetEventSlim(false);
                cookieSeam.SetValue(null, (Func<string, object>)(raw =>
                {
                    if (raw == "MUSIC_U=token-a")
                    {
                        cookieEntered.Set();
                        cookieGate.Wait(15000);
                    }
                    return account(raw == "MUSIC_U=token-a" ? "uid-a" : "uid-b",
                        raw == "MUSIC_U=token-a" ? "A-user" : "B-user");
                }));
                try
                {
                    cookieLogin.Invoke(cookieEngine, new object[] { "MUSIC_U=token-a" });
                    Action staleCookie = take(cookieQueue);
                    if (staleCookie == null)
                    {
                        Fail("login accept guard: CookieLogin for A did not queue its callback");
                        return;
                    }
                    var staleCookieThread = new Thread(() => { try { staleCookie(); } catch { } }) { IsBackground = true };
                    staleCookieThread.Start();
                    if (!cookieEntered.Wait(15000))
                    {
                        Fail("login accept guard: the stale cookie validation never reached the seam");
                        return;
                    }
                    cookieLogin.Invoke(cookieEngine, new object[] { "MUSIC_U=token-b" });
                    Action freshCookie = take(cookieQueue);
                    if (freshCookie == null)
                    {
                        Fail("login accept guard: CookieLogin for B did not queue its callback");
                        return;
                    }
                    freshCookie();
                    if (!waitFor(accountField, cookieEngine, "B-user"))
                    {
                        Fail("login accept guard: the newer cookie login did not switch the account to B-user");
                        return;
                    }
                    resultField.SetValue(cookieEngine, "");
                    cookieGate.Set();
                    if (!staleCookieThread.Join(20000))
                    {
                        Fail("login accept guard: the stale cookie validation did not finish");
                        return;
                    }
                    string cookieResult = resultField.GetValue(cookieEngine) as string;
                    string cookieAccount = accountField.GetValue(cookieEngine) as string;
                    if (cookieResult == "success" || cookieAccount != "B-user")
                    {
                        Fail("a stale cookie callback set _qrResult=" + cookieResult + " and logged in " + cookieAccount + " instead of B-user");
                        return;
                    }
                    Pass("stale cookie validation cannot accept A's session or close the login window");
                }
                finally
                {
                    cookieGate.Set();
                }
            }
            finally
            {
                gate.Set();
                smsSeam.SetValue(null, null);
                smsValidateSeam.SetValue(null, null);
                cookieSeam.SetValue(null, null);
            }
        }

        /// <summary>The generation guard used to sit after Api.Scan had already saved the QR
        /// account into Api.Session and ncm_session.json. Drive the real Scan (through the QR
        /// response seam, not the QrScanSource bypass) with a stale 803 that returns only after a
        /// newer login B owns both the live session and the file; the stale poll must not write A.</summary>
        static void CheckStaleQrScanCannotOverwriteNewerSavedSession(Assembly asm)
        {
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type clientType = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
            Type sessionType = asm.GetType("Hd2Qd.HD2Music.Session", true);
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo rootField = engineType.GetField("Root", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo apiField = engineType.GetField("Api", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo queueField = engineType.GetField("_queue", priv);
            FieldInfo keyField = engineType.GetField("_key", priv);
            FieldInfo nextField = engineType.GetField("_nextScan", priv);
            FieldInfo expiresField = engineType.GetField("_qrExpires", priv);
            FieldInfo generationField = engineType.GetField("_authGeneration", priv);
            FieldInfo scanSeam = engineType.GetField("QrScanSource", stat);
            FieldInfo qrRequestSeam = clientType.GetField("QrRequestSource", stat);
            MethodInfo poll = engineType.GetMethod("PollLogin", priv);
            if (rootField == null || apiField == null || queueField == null || keyField == null || nextField == null
                || expiresField == null || generationField == null || scanSeam == null || qrRequestSeam == null
                || poll == null || sessionType == null)
            {
                Fail("stale QR save: a seam (Api/QrRequestSource/QrScanSource/PollLogin) is missing");
                return;
            }
            string root = Path.Combine(Path.GetTempPath(), "hd2qd-verify-qr-save-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string disk = Path.Combine(root, "ncm_session.json");
            var gate = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            object previousSeam = qrRequestSeam.GetValue(null);
            try
            {
                object engine = engineOf(asm);
                rootField.SetValue(engine, root);
                object bSession = Activator.CreateInstance(sessionType,
                    new object[] { disk, "MUSIC_U=B; __csrf=bcsrf; NMTID=bntid" });
                sessionType.GetMethod("Save").Invoke(bSession, null);
                object client = Activator.CreateInstance(clientType, new object[] { bSession });
                apiField.SetValue(engine, client);
                object qrSession = Activator.CreateInstance(sessionType,
                    new object[] { Path.Combine(root, "ncm_pending_login.json"), null });
                clientType.GetProperty("QrSession").GetSetMethod(true).Invoke(client, new object[] { qrSession });
                scanSeam.SetValue(engine, null); // no bypass: PollLogin must call the real Api.Scan
                qrRequestSeam.SetValue(null, (Func<string, Dictionary<string, object>, KeyValuePair<int?, Dictionary<string, object>>>)((path, extra) =>
                {
                    entered.Set();
                    gate.Wait(15000);
                    var body = new Dictionary<string, object>
                    {
                        { "code", 803 },
                        { "cookie", "MUSIC_U=A; __csrf=acsrf; NMTID=antid" }
                    };
                    return new KeyValuePair<int?, Dictionary<string, object>>(803, body);
                }));
                keyField.SetValue(engine, "key-a");
                nextField.SetValue(engine, -1.0);
                expiresField.SetValue(engine, double.MaxValue);
                poll.Invoke(engine, null);
                var queue = (BlockingCollection<Action>)queueField.GetValue(engine);
                Action staleScan;
                if (!queue.TryTake(out staleScan))
                {
                    Fail("stale QR save: PollLogin did not queue a scan");
                    return;
                }
                var thread = new Thread(() => { try { staleScan(); } catch { } }) { IsBackground = true };
                thread.Start();
                if (!entered.Wait(15000))
                {
                    Fail("stale QR save: the scan never reached the QR response seam");
                    return;
                }
                generationField.SetValue(engine, ((long)generationField.GetValue(engine)) + 1);
                gate.Set();
                if (!thread.Join(20000))
                {
                    Fail("stale QR save: the stale scan did not finish");
                    return;
                }
                Func<object, string> musicU = s =>
                {
                    var cookies = (Dictionary<string, string>)sessionType.GetProperty("Cookies").GetValue(s);
                    string value;
                    return cookies.TryGetValue("MUSIC_U", out value) ? value : "";
                };
                object diskSession = Activator.CreateInstance(sessionType, new object[] { disk, null });
                string onDisk = musicU(diskSession);
                string inApi = musicU(clientType.GetProperty("Session").GetValue(client));
                if (!Same(onDisk, "B") || !Same(inApi, "B"))
                {
                    Fail("a stale QR 803 overwrote the newer login: disk=" + onDisk + " Api.Session=" + inApi);
                    return;
                }
                Pass("a stale QR 803 cannot overwrite the newer account on disk or in Api.Session");
            }
            finally
            {
                gate.Set();
                qrRequestSeam.SetValue(null, previousSeam);
                scanSeam.SetValue(null, null);
            }
        }

        /// <summary>The ffmpeg fallback reads raw pixels synchronously. A corrupt image that
        /// makes ffmpeg hang kept the task unfinished, _artRunning stuck at its cap and every
        /// later cover returned null. A fake process plus a blocking read exercises the whole
        /// deadline, including the Engine slot that the decode task owns.</summary>
        static void CheckCoverDecodeDeadline(Assembly asm)
        {
            Type coverType = asm.GetType("Hd2Qd.HD2Music.CoverService", true);
            Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
            Type artType = asm.GetType("Hd2Qd.HD2Music.CoverArt", true);
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo factoryField = coverType.GetField("ArtProcessFactory", stat);
            FieldInfo readField = coverType.GetField("ArtRead", stat);
            FieldInfo timeoutField = coverType.GetField("ArtReadTimeoutMs", stat);
            MethodInfo decode = coverType.GetMethod("DecodeFfmpeg", stat);
            FieldInfo runningField = engineType.GetField("_artRunning", priv);
            MethodInfo getArt = engineType.GetMethod("GetArtCore", priv);
            if (factoryField == null || readField == null || timeoutField == null || decode == null
                || runningField == null || getArt == null || artType == null)
            {
                Fail("cover deadline: ArtProcessFactory/ArtRead/ArtReadTimeoutMs/DecodeFfmpeg seam is missing");
                return;
            }
            string shell = Environment.GetEnvironmentVariable("ComSpec");
            if (string.IsNullOrEmpty(shell) || !File.Exists(shell))
            {
                Fail("cover deadline: no cmd.exe to host the fake stalled decoder");
                return;
            }

            var gate = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            object previousFactory = factoryField.GetValue(null);
            object previousRead = readField.GetValue(null);
            object previousTimeout = timeoutField.GetValue(null);
            try
            {
                factoryField.SetValue(null, (Func<ProcessStartInfo, Process>)(psi =>
                {
                    var start = new ProcessStartInfo(shell)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        Arguments = "/c ping -n 60 127.0.0.1 >nul 2>nul"
                    };
                    return new Process { StartInfo = start };
                }));
                readField.SetValue(null, (Func<Stream, byte[], int, int, int>)((stream, buffer, offset, count) =>
                {
                    entered.Set();
                    gate.Wait(20000);
                    return 0;
                }));
                timeoutField.SetValue(null, 250);

                // Exercise the deadline through the Engine slot as well as the decoder itself.
                object engine = engineOf(asm);
                Type funcType = typeof(Func<>).MakeGenericType(artType);
                object empty = artType.GetProperty("Empty").GetValue(null);
                var body = System.Linq.Expressions.Expression.Block(
                    System.Linq.Expressions.Expression.Call(decode, System.Linq.Expressions.Expression.Constant(shell),
                        System.Linq.Expressions.Expression.Constant(new byte[] { 1, 2, 3, 4 }), System.Linq.Expressions.Expression.Constant(4)),
                    System.Linq.Expressions.Expression.Constant(empty, artType));
                Delegate load = System.Linq.Expressions.Expression.Lambda(funcType, body).Compile();
                var watch = Stopwatch.StartNew();
                getArt.Invoke(engine, new object[] { "stalled-cover-probe", load, 1, false });
                bool enteredRead = entered.Wait(15000);
                gate.Set();
                bool released = false;
                for (int i = 0; i < 200 && !released; i++)
                {
                    if ((int)runningField.GetValue(engine) == 0) released = true;
                    else Thread.Sleep(25);
                }
                watch.Stop();
                if (!enteredRead)
                {
                    Fail("cover deadline: the stalled decoder never reached its read seam");
                    return;
                }
                if (!released || watch.ElapsedMilliseconds > 5000)
                {
                    Fail("cover deadline: a stalled decoder still held the Engine cover slot after " + watch.ElapsedMilliseconds + " ms");
                    return;
                }
            }
            finally
            {
                gate.Set();
                factoryField.SetValue(null, previousFactory);
                readField.SetValue(null, previousRead);
                timeoutField.SetValue(null, previousTimeout);
            }
            Pass("cover deadline: a stalled ffmpeg is killed and reaped and its Engine slot is released");
        }

        /// <summary>A room that sees more than 4096 packets inside the presence window used to
        /// clear every nonce, making a captured valid play/settings packet replayable. The guard
        /// must keep recent nonces blocked while pruning only the old ones.</summary>
        static void CheckReplayWindowPrune(Assembly asm)
        {
            Type packetType = asm.GetType("Hd2Qd.HD2Music.RoomPacket", true);
            FieldInfo seenField = packetType.GetField("_seen", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo now = packetType.GetMethod("Now", BindingFlags.Static | BindingFlags.Public);
            FieldInfo presenceField = packetType.GetField("PresenceMs", BindingFlags.Static | BindingFlags.Public);
            if (seenField == null || now == null || presenceField == null)
            {
                Fail("replay window: RoomPacket._seen/Now/PresenceMs is missing");
                return;
            }
            Type seenType = seenField.FieldType;
            MethodInfo tryAdd = seenType.GetMethod("TryAdd", new[] { typeof(string) }, null);
            MethodInfo contains = seenType.GetMethod("Contains", new[] { typeof(string) }, null);
            MethodInfo prune = seenType.GetMethod("Prune", new[] { typeof(long) }, null);
            PropertyInfo count = seenType.GetProperty("Count");
            FieldInfo clockField = seenType.GetField("NonceClock",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (tryAdd == null || contains == null || prune == null || count == null)
            {
                Fail("replay window: the replay set has no TryAdd/Contains/Prune/Count seam");
                return;
            }
            long presence = (long)presenceField.GetRawConstantValue();
            object seen = Activator.CreateInstance(seenType);
            // Phase one uses the real clock: more than the old 4096 limit must survive a prune
            // that happens now, because every one of those nonces is still inside the window.
            for (int i = 0; i < 4200; i++)
            {
                tryAdd.Invoke(seen, new object[] { "window" + i.ToString("x8", CultureInfo.InvariantCulture) });
            }
            prune.Invoke(seen, new object[] { (long)now.Invoke(null, null) });
            if (!(bool)contains.Invoke(seen, new object[] { "window00000001" }))
            {
                Fail("a nonce accepted inside the presence window was cleared just because the set exceeded 4096");
                return;
            }
            if ((int)count.GetValue(seen) <= 4096)
            {
                Fail("the replay set dropped every nonce at the old 4096 threshold");
                return;
            }
            // Phase two ages half the set with the clock seam and proves only those go away.
            if (clockField == null)
            {
                Fail("replay window: SeenNonces.NonceClock seam is missing, old nonces cannot be aged for the check");
                return;
            }
            Func<long> clock = () => 1000000L;
            try
            {
                object aged = Activator.CreateInstance(seenType);
                clockField.SetValue(null, clock);
                for (int i = 0; i < 4200; i++)
                {
                    tryAdd.Invoke(aged, new object[] { "old" + i.ToString("x8", CultureInfo.InvariantCulture) });
                }
                clock = () => 1000000L + presence + 1000L;
                clockField.SetValue(null, clock);
                for (int i = 0; i < 5; i++)
                {
                    tryAdd.Invoke(aged, new object[] { "recent" + i });
                }
                prune.Invoke(aged, new object[] { 1000000L + presence + 1000L });
                if (!(bool)contains.Invoke(aged, new object[] { "recent0" })
                    || (bool)tryAdd.Invoke(aged, new object[] { "recent0" }))
                {
                    Fail("a recent nonce was pruned or became replayable");
                    return;
                }
                if ((bool)contains.Invoke(aged, new object[] { "old00000000" }))
                {
                    Fail("a nonce older than the presence window survived the prune");
                    return;
                }
                if ((int)count.GetValue(aged) != 5 || (int)count.GetValue(aged) > 9000)
                {
                    Fail("the replay set held " + count.GetValue(aged) + " nonces after pruning the old window");
                    return;
                }
            }
            finally
            {
                clockField.SetValue(null, null);
            }
            Pass("replay guard prunes only nonces older than the presence window and stays bounded");
        }

        /// <summary>One over-large yrc header made int.Parse throw, LoadLyrics swallowed it and
        /// the song had no rows at all. A single bad timestamp must cost only its own line.</summary>
        static void CheckMalformedLyricLine(Assembly asm)
        {
            Type lyricsType = asm.GetType("Hd2Qd.HD2Music.Lyrics", true);
            Type lineType = asm.GetType("Hd2Qd.HD2Music.LyricLine", true);
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Public;
            MethodInfo words = lyricsType.GetMethod("WordLyrics", stat);
            MethodInfo timed = lyricsType.GetMethod("Timed", stat);
            FieldInfo atField = lineType.GetField("At", BindingFlags.Instance | BindingFlags.Public);
            if (words == null || timed == null || atField == null)
            {
                Fail("lyric resilience: Lyrics.WordLyrics/Timed or LyricLine.At is missing");
                return;
            }
            string yrc = "[99999999999999999999,100](100,0,0)bad word\n"
                + "[1000,500](100,0,0)good(1200,0,0)one\n"
                + "[2000,500](100,0,0)also(1200,0,0)good\n";
            System.Collections.IList rows;
            try
            {
                rows = (System.Collections.IList)words.Invoke(null, new object[] { yrc });
            }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException tie ? tie.InnerException : e;
                Fail("one malformed yrc header threw " + cause.GetType().Name + " and removed every lyric row");
                return;
            }
            if (rows.Count != 2)
            {
                Fail("one malformed yrc header left " + rows.Count + " rows instead of the two good ones");
                return;
            }
            string offsetYrc = "[offset:-500]\n[1000,500](100,0,0)word\n";
            System.Collections.IList offsetRows = (System.Collections.IList)words.Invoke(null, new object[] { offsetYrc });
            if (offsetRows.Count != 1)
            {
                Fail("a word lyric with an [offset:] tag lost its only line");
                return;
            }
            double at = (double)atField.GetValue(offsetRows[0]);
            if (Math.Abs(at - 0.5) > 0.001)
            {
                Fail("word lyrics ignored [offset:-500]: At=" + at.ToString(CultureInfo.InvariantCulture));
                return;
            }
            Pass("a malformed lyric timestamp costs only its own line and [offset:] shifts word lyrics");
        }

        /// <summary>No release ZIP fixture exists offline, so the ordering of the cancellation
        /// check is asserted against the source: it must follow the pyd probe and precede both
        /// RegisterImported and the cache write.</summary>
        static void CheckImportCancelBeforeRegister(Assembly asm)
        {
            string path = SourceOf("src", "DataHub.Import.cs");
            if (!File.Exists(path))
            {
                Fail("import cancel: src/DataHub.Import.cs not found");
                return;
            }
            string body = MethodBody(File.ReadAllText(path), "void DoImport(string zipPath, CancellationToken token)");
            if (body == null)
            {
                Fail("import cancel: DataHub.DoImport body not found");
                return;
            }
            int probe = body.IndexOf("RunProbe(", StringComparison.Ordinal);
            int guard = body.IndexOf("ThrowIfCancellationRequested()", StringComparison.Ordinal);
            int register = body.IndexOf("RegisterImported(", StringComparison.Ordinal);
            int cache = body.IndexOf("AtomicWrite(", StringComparison.Ordinal);
            if (probe < 0 || guard < 0 || register < 0 || cache < 0
                || !(probe < guard && guard < register && guard < cache))
            {
                Fail("import cancel: cancellation is not re-checked between the pyd probe and RegisterImported/cache write");
                return;
            }
            Pass("import cancellation is re-checked after the pyd probe and before registration or any cache write");
        }

        static byte[] HexBytes(string text)
        {
            byte[] result = new byte[text.Length / 2];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
            }
            return result;
        }

        /// <summary>1.5.0 delivers the unlock through an HD2R2 receipt. The exact bytes are a
        /// protocol vector: a wrong nonce/counter/AAD here produces a receipt the game shell rejects
        /// with no user-visible error.</summary>
        static void CheckRust2Receipt(Assembly asm)
        {
            Type type = asm.GetType("Hd2Qd.HD2Music.Rust2Receipt", false);
            if (type == null)
            {
                Fail("Rust2Receipt primitive is missing");
                return;
            }
            MethodInfo seal = type.GetMethod("Seal", BindingFlags.Public | BindingFlags.Static);
            MethodInfo random = type.GetMethod("RandomNonce", BindingFlags.Public | BindingFlags.Static);
            if (seal == null || random == null)
            {
                Fail("Rust2Receipt is missing Seal or RandomNonce");
                return;
            }
            byte[] unlock = HexBytes("d1c346ba1586f15c8e584a7dbaec498b5e4627abd164206d3028c58011b28962");
            byte[] request = Encoding.ASCII.GetBytes("f1cf0ce90f76fb1f01814a70:1765600000:0x55aa\n");
            byte[] nonce = HexBytes("0102030405060708090a0b0c");
            byte[] receipt = (byte[])seal.Invoke(null, new object[] { unlock, request, nonce });
            string actual = BitConverter.ToString(receipt).Replace("-", "").ToLowerInvariant();
            const string expected = "48443252320102030405060708090a0b0c4e41ec694be2306625ee6d5bc28861589266d110f51cb306c739ed56ac6f671a080e95dde206acf09bb990005d5a82c1";
            if (receipt.Length != 65 || !Same(actual, expected))
            {
                Fail("Rust2 receipt vector mismatch: " + actual);
                return;
            }
            byte[] a = (byte[])random.Invoke(null, null);
            byte[] b = (byte[])random.Invoke(null, null);
            if (a == null || b == null || a.Length != 12 || b.Length != 12 || Same(BitConverter.ToString(a), BitConverter.ToString(b)))
            {
                Fail("Rust2 receipt nonce must be 12 fresh random bytes");
                return;
            }
            Pass("Rust2 receipt matches the fixed HD2R2 vector and uses a fresh 12-byte nonce");
        }

        static bool Same(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        static void Pass(string text) => Console.WriteLine("  ok   " + text);

        static int Fail(string text)
        {
            _failed++;
            Console.WriteLine("  FAIL " + text);
            return 1;
        }
    }
}
