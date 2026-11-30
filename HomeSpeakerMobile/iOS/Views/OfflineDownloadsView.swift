import SwiftUI

struct OfflineDownloadsView: View {
    @Environment(ConnectionStore.self) private var store
    @Environment(OfflineDownloadsStore.self) private var offlineDownloads
    @State private var showingClearConfirmation = false
    @State private var pendingRemoval: PendingRemoval?

    /// A "keep offline" selection waiting for the user to confirm its removal.
    private enum PendingRemoval {
        case artist(OfflineArtistSelection)
        case album(OfflineAlbumSelection)
        case track(OfflineTrackSelection)
    }

    var body: some View {
        List {
            summarySection
            selectionsSection
            downloadsSection
            clearSection
        }
        .navigationTitle("Offline")
        .refreshable { await offlineDownloads.refreshLibrary(force: true) }
        .task {
            offlineDownloads.updateConnection(store.selectedConnection)
        }
        .confirmationDialog(
            "Remove all offline music from this device?",
            isPresented: $showingClearConfirmation,
            titleVisibility: .visible
        ) {
            Button("Remove All Downloads", role: .destructive) {
                offlineDownloads.clearAllOfflineFiles()
            }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("This deletes every downloaded file and clears your offline selections. Nothing is removed from the server.")
        }
        .confirmationDialog(
            "Stop Keeping Offline?",
            isPresented: Binding(
                get: { pendingRemoval != nil },
                set: { if !$0 { pendingRemoval = nil } }
            ),
            titleVisibility: .visible,
            presenting: pendingRemoval
        ) { removal in
            Button("Remove \(removalName(removal))", role: .destructive) {
                remove(removal)
            }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text("Its downloaded songs are deleted from this iPhone unless something else keeps them. Nothing is removed from the server.")
        }
        .toolbar {
            if offlineDownloads.managedSongs.contains(where: { $0.status == .failed }) {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Retry Failed") {
                        offlineDownloads.retryFailedDownloads()
                    }
                }
            }
        }
    }

    private func removalName(_ removal: PendingRemoval) -> String {
        switch removal {
        case .artist(let selection): return selection.artist
        case .album(let selection): return selection.album
        case .track(let selection): return offlineDownloads.trackTitle(for: selection)
        }
    }

    private func remove(_ removal: PendingRemoval) {
        switch removal {
        case .artist(let selection): offlineDownloads.removeArtistSelection(selection)
        case .album(let selection): offlineDownloads.removeAlbumSelection(selection)
        case .track(let selection): offlineDownloads.removeTrackSelection(selection)
        }
    }

    private var summarySection: some View {
        Section("Summary") {
            LabeledContent("Server", value: store.selectedConnection?.name ?? "No server")
            LabeledContent("Saved Tracks", value: "\(offlineDownloads.downloadCount)")
            LabeledContent("Pending", value: "\(offlineDownloads.pendingCount)")
            if offlineDownloads.failedCount > 0 {
                LabeledContent("Failed", value: "\(offlineDownloads.failedCount)")
            }
            LabeledContent("Storage", value: offlineDownloads.storageDescription)
            if offlineDownloads.isLoadingLibrary {
                HStack(spacing: 8) {
                    ProgressView()
                    Text("Refreshing download list…")
                        .foregroundStyle(.secondary)
                }
            } else if let error = offlineDownloads.lastError {
                Text(error)
                    .font(.caption)
                    .foregroundStyle(.red)
            }
        }
    }

    @ViewBuilder
    private var selectionsSection: some View {
        if offlineDownloads.currentArtistSelections.isEmpty &&
            offlineDownloads.currentAlbumSelections.isEmpty &&
            offlineDownloads.currentTrackSelections.isEmpty {
            Section("Keep Offline") {
                ContentUnavailableView(
                    "Nothing marked yet",
                    systemImage: "arrow.down.circle",
                    description: Text("Use the download buttons in Library to keep artists, albums, or tracks on this iPhone.")
                )
            }
        } else {
            if !offlineDownloads.currentArtistSelections.isEmpty {
                Section("Artists") {
                    ForEach(offlineDownloads.currentArtistSelections) { selection in
                        HStack {
                            Label(selection.artist, systemImage: "music.mic")
                            Spacer()
                            Text(songCountText(offlineDownloads.songCount(for: selection)))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        .swipeActions(edge: .trailing) {
                            Button {
                                pendingRemoval = .artist(selection)
                            } label: {
                                Label("Remove", systemImage: "trash")
                            }
                            .tint(.red)
                        }
                    }
                }
            }

            if !offlineDownloads.currentAlbumSelections.isEmpty {
                Section("Albums") {
                    ForEach(offlineDownloads.currentAlbumSelections) { selection in
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(selection.album)
                                Text(selection.artist)
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            Text(songCountText(offlineDownloads.songCount(for: selection)))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        .swipeActions(edge: .trailing) {
                            Button {
                                pendingRemoval = .album(selection)
                            } label: {
                                Label("Remove", systemImage: "trash")
                            }
                            .tint(.red)
                        }
                    }
                }
            }

            if !offlineDownloads.currentTrackSelections.isEmpty {
                Section("Tracks") {
                    ForEach(offlineDownloads.currentTrackSelections) { selection in
                        VStack(alignment: .leading, spacing: 2) {
                            Text(offlineDownloads.trackTitle(for: selection))
                            Text(offlineDownloads.trackSubtitle(for: selection))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        .swipeActions(edge: .trailing) {
                            Button {
                                pendingRemoval = .track(selection)
                            } label: {
                                Label("Remove", systemImage: "trash")
                            }
                            .tint(.red)
                        }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private var downloadsSection: some View {
        Section("Downloads") {
            if offlineDownloads.managedSongs.isEmpty {
                Text("No downloads in progress.")
                    .foregroundStyle(.secondary)
            } else {
                ForEach(offlineDownloads.managedSongs) { song in
                    HStack(spacing: 12) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(song.title)
                                .lineLimit(1)
                            Text("\(song.artist) • \(song.album)")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                            if let failure = song.failureReason, song.status == .failed {
                                Text(failure)
                                    .font(.caption2)
                                    .foregroundStyle(.red)
                                    .lineLimit(2)
                            }
                        }
                        Spacer()
                        statusView(for: song)
                    }
                }
            }
        }
    }

    private var clearSection: some View {
        Section {
            Button(role: .destructive) {
                showingClearConfirmation = true
            } label: {
                Label("Remove All Downloads", systemImage: "trash")
            }
        } footer: {
            Text("Deletes every offline file stored on this device.")
        }
    }

    private func songCountText(_ count: Int) -> String {
        count == 1 ? "1 song" : "\(count) songs"
    }

    @ViewBuilder
    private func statusView(for song: OfflineManagedSong) -> some View {
        switch song.status {
        case .downloading:
            ProgressView()
                .frame(width: 24, height: 24)
        case .failed:
            Button {
                offlineDownloads.retry(song)
            } label: {
                Image(systemName: "exclamationmark.arrow.trianglehead.2.clockwise.rotate.90")
                    .foregroundStyle(.red)
            }
            .buttonStyle(.borderless)
        case .downloaded:
            Image(systemName: "checkmark.circle.fill")
                .foregroundStyle(.green)
        case .queued:
            Image(systemName: "arrow.down.circle.fill")
                .foregroundStyle(.blue)
        case .pending:
            Image(systemName: "arrow.down.circle")
                .foregroundStyle(.secondary)
        case .notTracked:
            EmptyView()
        }
    }
}
