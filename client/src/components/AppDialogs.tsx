import { Suspense } from 'react';
import {
  ChannelManager, FireToneManager, SettingsManager, AliasManager, RfDebugDialog,
  SystemDebugDialog, StatsDialog, UpdateManager, CommandPalette,
} from '../lazyDialogs';
import type { ScannerApp } from '../hooks/useScannerApp';

/**
 * The app's dialogs. They are code-split and mounted on first open; after that they stay
 * mounted so their close animations and internal state behave as before.
 */
export default function AppDialogs({ app }: { app: ScannerApp }) {
  const { dialogs, dialog, scanner, scannerState, manualHold } = app;
  return (
    <Suspense fallback={null}>
      {dialogs.wasOpened('channels') && (
        <ChannelManager
          open={dialogs.isOpen('channels')}
          onClose={dialog.channels.close}
          channels={scanner.channels}
          onSave={scanner.handleSaveChannel}
          onDelete={scanner.handleDeleteChannel}
        />
      )}
      {dialogs.wasOpened('fireTones') && (
        <FireToneManager
          open={dialogs.isOpen('fireTones')}
          onClose={dialog.fireTones.close}
          tones={scanner.fireTones}
          onSave={scanner.handleSaveFireTone}
          onDelete={scanner.handleDeleteFireTone}
        />
      )}
      {dialogs.wasOpened('settings') && (
        <SettingsManager
          open={dialogs.isOpen('settings')}
          onClose={dialog.settings.close}
          onRecordingsDeleted={app.clearCallLog}
          // Only needed while open; withholding it lets the closed dialog skip state updates.
          scannerState={dialogs.isOpen('settings') ? scannerState : undefined}
          onOpenSystemDebug={dialog.systemDebug.open}
          onOpenRfDebug={app.openDebug}
        />
      )}
      {dialogs.wasOpened('aliases') && (
        <AliasManager
          open={dialogs.isOpen('aliases')}
          onClose={dialog.aliases.close}
          candidates={scanner.aliasCandidates}
          aliases={scanner.aliases}
          onSave={scanner.handleSaveAlias}
          onDelete={scanner.handleDeleteAlias}
          onImport={scanner.importAliases}
          onOpened={app.loadAliasCandidates}
        />
      )}
      {dialogs.wasOpened('update') && (
        <UpdateManager
          open={dialogs.isOpen('update')}
          onClose={dialog.update.close}
          log={scanner.updateLog}
          state={scanner.updateState}
          onSeed={scanner.seedUpdate}
        />
      )}
      {dialogs.wasOpened('palette') && (
        <CommandPalette
          open={dialogs.isOpen('palette')}
          onClose={dialog.palette.close}
          channels={scanner.channels}
          manualHold={manualHold}
          onHold={app.handleHold}
          onResume={app.resumeScan}
          onSkip={app.skipCurrent}
          onOpenSettings={dialog.settings.open}
          onOpenFireTones={dialog.fireTones.open}
          onOpenChannels={dialog.channels.open}
          onOpenAliases={dialog.aliases.open}
          onOpenStats={dialog.stats.open}
          onOpenDebug={app.openDebug}
          onOpenSystemDebug={dialog.systemDebug.open}
          onToggleFullscreen={app.toggleFullscreen}
          onOpenMap={app.mapAvailable ? app.openMap : undefined}
        />
      )}
      {dialogs.wasOpened('rfDebug') && (
        <RfDebugDialog
          open={dialogs.isOpen('rfDebug')}
          onClose={app.closeDebug}
          scannerState={scannerState}
          debugFreq={app.debugFreq}
          onDebugFreqChange={app.setDebugFreq}
          debugGain={app.debugGain}
          onDebugGainChange={app.setDebugGain}
          debugDevice={app.debugDevice}
          onDebugDeviceChange={app.setDebugDevice}
          onTune={app.tuneDebug}
        />
      )}
      {dialogs.wasOpened('stats') && (
        <StatsDialog
          open={dialogs.isOpen('stats')}
          onClose={dialog.stats.close}
          nameFor={scanner.nameFor}
        />
      )}
      {dialogs.wasOpened('systemDebug') && (
        <SystemDebugDialog
          open={dialogs.isOpen('systemDebug')}
          onClose={dialog.systemDebug.close}
          onDownloadSupport={app.downloadSupportPackage}
        />
      )}
    </Suspense>
  );
}
