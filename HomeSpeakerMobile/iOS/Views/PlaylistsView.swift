import SwiftUI

struct PlaylistsView: View {
    @Environment(ConnectionStore.self) private var store
    @Environment(LocalPlayer.self) private var localPlayer
    @Environment(OfflineDownloadsStore.self) private var offlineDownloads
    @State private var playlists: [Playlist] = []
    @State private var isLoading = false
    @State private var renamingPlaylist: Playlist?
    @State private var newName = ""
    @State private var actionMessage: String?
    @State private var loadError: String?
    @State private var deletingPlaylist: Playlist?

    var body: some View {
        NavigationStack {
            Group {
                if isLoading && displayedPlaylists.isEmpty {
                    ProgressView("Loading playlists…")
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if let loadError, playlists.isEmpty {
                    ContentUnavailableView {
                        Label("Couldn't Load Playlists", systemImage: "exclamationmark.triangle")
                    } description: {
                        Text(loadError)
                    } actions: {
                        Button("Retry") { Task { await load() } }
                            .buttonStyle(.borderedProminent)
                    }
                } else if displayedPlaylists.isEmpty {
                    ContentUnavailableView {
                        Label(
                            localPlayer.destination == .device ? "No Downloaded Playlists" : "No Playlists",
                            systemImage: "music.quarternote.3"
                        )
                    } description: {
                        Text(
                            localPlayer.destination == .device
                                ? "Only playlists with downloaded songs are shown for This iPhone."
                                : "Create playlists by saving the current queue."
                        )
                    }
                } else {
                    playlistList
                }
            }
            .navigationTitle("Playlists")
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    destinationToggle
                }
            }
            .refreshable { await load() }
            .task { await load() }
            .overlay(alignment: .bottom) {
                if let msg = actionMessage {
                    Text(msg)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 8)
                        .background(.regularMaterial, in: Capsule())
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
            .alert("Rename Playlist", isPresented: Binding(
                get: { renamingPlaylist != nil },
                set: { if !$0 { renamingPlaylist = nil } }
            )) {
                TextField("Name", text: $newName)
                Button("Rename") {
                    // Capture now: dismissing the alert clears renamingPlaylist.
                    if let playlist = renamingPlaylist {
                        Task { await rename(playlist) }
                    }
                }
                Button("Cancel", role: .cancel) { renamingPlaylist = nil }
            }
            .confirmationDialog(
                "Delete Playlist?",
                isPresented: Binding(
                    get: { deletingPlaylist != nil },
                    set: { if !$0 { deletingPlaylist = nil } }
                ),
                titleVisibility: .visible,
                presenting: deletingPlaylist
            ) { playlist in
                Button("Delete \u{201C}\(playlist.name)\u{201D}", role: .destructive) {
                    Task { await delete(playlist: playlist) }
                }
                Button("Cancel", role: .cancel) {}
            } message: { _ in
                Text("This removes the playlist from the speaker. The songs stay in the library.")
            }
        }
    }

    private var destinationToggle: some View {
        Menu {
            Button {
                localPlayer.destination = .speaker
            } label: {
                Label("Speaker", systemImage: "hifispeaker.fill")
            }
            Button {
                localPlayer.destination = .device
            } label: {
                Label("This iPhone", systemImage: "iphone")
            }
        } label: {
            Image(systemName: localPlayer.destination == .speaker ? "hifispeaker.fill" : "iphone")
        }
    }

    private var playlistList: some View {
        List {
            ForEach(displayedPlaylists) { playlist in
                NavigationLink {
                    PlaylistDetailView(playlist: playlist) {
                        Task { await load() }
                    }
                } label: {
                    HStack {
                        Image(systemName: playlist.isAutomatic ? "sparkles" : "music.quarternote.3")
                            .foregroundStyle(Color.accentColor)
                            .frame(width: 32)
                        VStack(alignment: .leading) {
                            HStack(spacing: 6) {
                                Text(playlist.name)
                                    .font(.body)
                                if playlist.isAutomatic {
                                    AutoPlaylistBadge()
                                }
                            }
                            Text("\(playlist.songs.count) songs")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button {
                            Task { await play(playlist: playlist) }
                        } label: {
                            Image(systemName: "play.fill")
                                .foregroundStyle(Color.accentColor)
                        }
                        .buttonStyle(.borderless)
                    }
                }
                .swipeActions(edge: .trailing) {
                    // Automatic playlists are rebuilt by the server, so they
                    // can't be renamed or deleted here.
                    if !playlist.isAutomatic {
                        // No destructive role: that would animate the row away
                        // before the delete is confirmed.
                        Button {
                            deletingPlaylist = playlist
                        } label: {
                            Label("Delete", systemImage: "trash")
                        }
                        .tint(.red)
                        Button {
                            newName = playlist.name
                            renamingPlaylist = playlist
                        } label: {
                            Label("Rename", systemImage: "pencil")
                        }
                        .tint(.orange)
                    }
                }
                .swipeActions(edge: .leading, allowsFullSwipe: false) {
                    if localPlayer.destination == .speaker {
                        Button {
                            Task { await download(playlist: playlist) }
                        } label: {
                            Label("Download", systemImage: "arrow.down.circle")
                        }
                        .tint(.blue)
                    }
                }
                .contextMenu {
                    if localPlayer.destination == .speaker {
                        Button {
                            Task { await download(playlist: playlist) }
                        } label: {
                            Label("Download Playlist", systemImage: "arrow.down.circle")
                        }
                    }
                }
            }
        }
    }

    private var displayedPlaylists: [Playlist] {
        guard localPlayer.destination == .device else { return playlists }
        let downloadedPaths = downloadedSongPathsForCurrentConnection
        guard !downloadedPaths.isEmpty else { return [] }
        return playlists.filter { playlist in
            playlist.songs.contains { song in
                guard let path = song.path, !path.isEmpty else { return false }
                return downloadedPaths.contains(path)
            }
        }
    }

    private var downloadedSongPathsForCurrentConnection: Set<String> {
        guard let connection = store.selectedConnection else { return [] }
        return Set(
            offlineDownloads.currentDownloadRecords
                .filter { $0.key.connectionId == connection.id }
                .map(\.key.songPath)
        )
    }

    private func load() async {
        guard let api = store.api else { return }
        isLoading = true
        defer { isLoading = false }
        do {
            playlists = try await api.getPlaylists()
            loadError = nil
        } catch {
            loadError = error.localizedDescription
            // With playlists already on screen, keep them and say what failed.
            if !playlists.isEmpty {
                showMessage("Couldn't refresh playlists: \(error.localizedDescription)", seconds: 4)
            }
        }
    }

    private func play(playlist: Playlist) async {
        if localPlayer.destination == .device {
            guard let connection = store.selectedConnection else { return }
            localPlayer.play(songs: playlist.songs, from: 0, connection: connection)
            showMessage("Playing on this iPhone: \(playlist.name)")
            return
        }
        guard let api = store.api else { return }
        do {
            try await api.playPlaylist(name: playlist.name)
            showMessage("Playing: \(playlist.name)")
        } catch {
            showMessage("Couldn't play \(playlist.name): \(error.localizedDescription)", seconds: 4)
        }
    }

    private func delete(playlist: Playlist) async {
        guard let api = store.api else { return }
        do {
            try await api.deletePlaylist(name: playlist.name)
            showMessage("Deleted \(playlist.name)")
        } catch {
            showMessage("Couldn't delete \(playlist.name): \(error.localizedDescription)", seconds: 4)
        }
        await load()
    }

    private func rename(_ playlist: Playlist) async {
        renamingPlaylist = nil
        let name = newName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, name != playlist.name, let api = store.api else { return }
        do {
            try await api.renamePlaylist(from: playlist.name, to: name)
        } catch {
            showMessage("Couldn't rename \(playlist.name): \(error.localizedDescription)", seconds: 4)
        }
        await load()
    }

    private func download(playlist: Playlist) async {
        guard localPlayer.destination == .speaker, let connection = store.selectedConnection else { return }
        await offlineDownloads.refreshLibrary(force: false)

        let added = offlineDownloads.keepTracksOffline(playlist.songs, connection: connection)
        showMessage(added > 0 ? "Downloading \(playlist.name)" : "\(playlist.name) is already downloaded")
    }

    private func showMessage(_ msg: String, seconds: Double = 2) {
        withAnimation { actionMessage = msg }
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            // A newer message keeps its own time on screen.
            if actionMessage == msg {
                withAnimation { actionMessage = nil }
            }
        }
    }
}

/// Marks a playlist the server builds and refreshes itself.
struct AutoPlaylistBadge: View {
    var body: some View {
        Text("Auto")
            .font(.caption2.weight(.semibold))
            .foregroundStyle(Color.accentColor)
            .padding(.horizontal, 6)
            .padding(.vertical, 2)
            .background(Color.accentColor.opacity(0.15), in: Capsule())
    }
}

struct PlaylistDetailView: View {
    let playlist: Playlist
    let onChanged: () -> Void

    @Environment(ConnectionStore.self) private var store
    @Environment(LocalPlayer.self) private var localPlayer
    @State private var songs: [Song]
    @State private var isEditingOrder = false
    @State private var removingSong: Song?
    @State private var actionMessage: String?

    init(playlist: Playlist, onChanged: @escaping () -> Void) {
        self.playlist = playlist
        self.onChanged = onChanged
        _songs = State(initialValue: playlist.songs)
    }

    var body: some View {
        List {
            if playlist.isAutomatic {
                Label("Built automatically from what you play. The speaker refreshes its songs every few hours.", systemImage: "sparkles")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
            ForEach(songs) { song in
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(song.displayTitle).lineLimit(1)
                        Text(song.displayArtist)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    Spacer()
                    if !isEditingOrder {
                        Button {
                            Task { await enqueueSong(song) }
                        } label: {
                            Image(systemName: "text.badge.plus")
                                .foregroundStyle(Color.accentColor)
                        }
                        .buttonStyle(.borderless)
                    }
                }
                .swipeActions(edge: .trailing) {
                    if !playlist.isAutomatic {
                        Button {
                            removingSong = song
                        } label: {
                            Label("Remove", systemImage: "minus.circle")
                        }
                        .tint(.red)
                    }
                }
            }
            .onMove(perform: moveAction)
        }
        .navigationTitle(playlist.name)
        .environment(\.editMode, .constant(isEditingOrder ? .active : .inactive))
        .toolbar {
            ToolbarItemGroup(placement: .topBarTrailing) {
                Button {
                    Task { await play() }
                } label: {
                    Image(systemName: "play.fill")
                }

                if !playlist.isAutomatic {
                    Button {
                        isEditingOrder.toggle()
                    } label: {
                        Text(isEditingOrder ? "Done" : "Reorder")
                    }
                }
            }
        }
        .confirmationDialog(
            "Remove from Playlist?",
            isPresented: Binding(
                get: { removingSong != nil },
                set: { if !$0 { removingSong = nil } }
            ),
            titleVisibility: .visible,
            presenting: removingSong
        ) { song in
            Button("Remove \u{201C}\(song.displayTitle)\u{201D}", role: .destructive) {
                Task { await removeSong(song) }
            }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text("The song stays in the library.")
        }
        .overlay(alignment: .bottom) {
            if let msg = actionMessage {
                Text(msg)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                    .background(.regularMaterial, in: Capsule())
                    .padding(.bottom, 8)
                    .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
    }

    /// Drag-to-reorder, off for automatic playlists (the server owns their order).
    private var moveAction: ((IndexSet, Int) -> Void)? {
        guard !playlist.isAutomatic else { return nil }
        return { from, to in
            let previous = songs
            songs.move(fromOffsets: from, toOffset: to)
            Task { await saveOrder(revertingTo: previous) }
        }
    }

    private func play() async {
        if localPlayer.destination == .device {
            guard let connection = store.selectedConnection else { return }
            localPlayer.play(songs: songs, from: 0, connection: connection)
            return
        }
        guard let api = store.api else { return }
        do {
            try await api.playPlaylist(name: playlist.name)
            showMessage("Playing: \(playlist.name)")
        } catch {
            showMessage("Couldn't play \(playlist.name): \(error.localizedDescription)", seconds: 4)
        }
    }

    private func enqueueSong(_ song: Song) async {
        if localPlayer.destination == .device {
            guard let connection = store.selectedConnection else { return }
            localPlayer.enqueue(songs: [song], connection: connection)
            return
        }
        guard let api = store.api else { return }
        do {
            try await api.enqueueSong(song.songId)
            showMessage("Added to queue")
        } catch {
            showMessage("Couldn't add \(song.displayTitle): \(error.localizedDescription)", seconds: 4)
        }
    }

    private func removeSong(_ song: Song) async {
        guard let api = store.api, let path = song.path else { return }
        let previous = songs
        songs.removeAll { $0.id == song.id }
        do {
            try await api.removeSongFromPlaylist(playlistName: playlist.name, songPath: path)
        } catch {
            songs = previous
            showMessage("Couldn't remove \(song.displayTitle): \(error.localizedDescription)", seconds: 4)
            return
        }
        onChanged()
    }

    private func saveOrder(revertingTo previous: [Song]) async {
        guard let api = store.api else { return }
        let paths = songs.compactMap(\.path)
        do {
            try await api.reorderPlaylist(name: playlist.name, songPaths: paths)
        } catch {
            songs = previous
            showMessage("Couldn't save the new order: \(error.localizedDescription)", seconds: 4)
            return
        }
        onChanged()
    }

    private func showMessage(_ msg: String, seconds: Double = 2) {
        withAnimation { actionMessage = msg }
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            if actionMessage == msg {
                withAnimation { actionMessage = nil }
            }
        }
    }
}
