import SwiftUI

private enum QueueTab { case speaker, device }

struct QueueView: View {
    @Environment(ConnectionStore.self) private var store
    @Environment(LocalPlayer.self) private var localPlayer
    @State private var serverQueue: [Song] = []
    @State private var isLoading = false
    @State private var showSavePlaylist = false
    @State private var newPlaylistName = ""
    @State private var selectedTab: QueueTab = .speaker
    @State private var isEditingLocalQueue = false
    @State private var loadError: String?
    @State private var actionMessage: String?

    private var showTabs: Bool { !localPlayer.songs.isEmpty }

    var body: some View {
        NavigationStack {
            Group {
                if showTabs {
                    tabbedQueue
                } else {
                    serverQueueContent
                }
            }
            .navigationTitle(showTabs ? "" : "Queue")
            .toolbar { toolbarContent }
            .refreshable { await loadServerQueue() }
            .task { await loadServerQueue() }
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
            .alert("Save as Playlist", isPresented: $showSavePlaylist) {
                TextField("Playlist Name", text: $newPlaylistName)
                Button("Save") { Task { await saveAsPlaylist() } }
                Button("Cancel", role: .cancel) {}
            }
        }
    }

    // MARK: - Tabbed layout (shown when local queue has content)

    private var tabbedQueue: some View {
        VStack(spacing: 0) {
            Picker("Queue", selection: $selectedTab) {
                Label("Speaker", systemImage: "hifispeaker.fill").tag(QueueTab.speaker)
                Label("This iPhone", systemImage: "iphone").tag(QueueTab.device)
            }
            .pickerStyle(.segmented)
            .padding(.horizontal)
            .padding(.vertical, 8)

            Divider()

            if selectedTab == .speaker {
                serverQueueContent
            } else {
                localQueueContent
            }
        }
    }

    // MARK: - Server queue

    private var serverQueueContent: some View {
        Group {
            if isLoading && serverQueue.isEmpty {
                ProgressView("Loading queue…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if let loadError, serverQueue.isEmpty {
                ContentUnavailableView {
                    Label("Couldn't Load Queue", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(loadError)
                } actions: {
                    Button("Retry") { Task { await loadServerQueue() } }
                        .buttonStyle(.borderedProminent)
                }
            } else if serverQueue.isEmpty {
                ContentUnavailableView {
                    Label("Queue is Empty", systemImage: "list.number")
                } description: {
                    Text("Add songs from the Library tab.")
                }
            } else {
                serverQueueList
            }
        }
    }

    private var serverQueueList: some View {
        List {
            ForEach(Array(serverQueue.enumerated()), id: \.element.id) { index, song in
                HStack {
                    Text("\(index + 1)")
                        .font(.caption.monospacedDigit())
                        .foregroundStyle(.tertiary)
                        .frame(width: 24, alignment: .trailing)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(song.displayTitle)
                            .font(.body)
                            .lineLimit(1)
                        Text(song.displayArtist)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }
                .swipeActions(edge: .trailing) {
                    Button(role: .destructive) {
                        Task { await removeServerSong(at: index) }
                    } label: {
                        Label("Remove", systemImage: "minus.circle")
                    }
                }
            }
            .onMove { from, to in
                serverQueue.move(fromOffsets: from, toOffset: to)
                Task {
                    if await reorderServerQueue() == false {
                        await loadServerQueue()
                    }
                }
            }
        }
        .environment(\.editMode, .constant(.active))
    }

    // MARK: - Local queue

    private var localQueueContent: some View {
        Group {
            if localPlayer.songs.isEmpty {
                ContentUnavailableView {
                    Label("Queue is Empty", systemImage: "iphone")
                } description: {
                    Text("Add songs from the Library or Playlists tab while set to This iPhone.")
                }
            } else {
                localQueueList
            }
        }
    }

    private var localQueueList: some View {
        List {
            ForEach(Array(localPlayer.songs.enumerated()), id: \.offset) { index, song in
                HStack {
                    if index == localPlayer.currentIndex {
                        Image(systemName: localPlayer.isPlaying ? "waveform" : "pause.fill")
                            .foregroundStyle(Color.accentColor)
                            .font(.caption)
                            .frame(width: 24, alignment: .center)
                    } else {
                        Text("\(index + 1)")
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.tertiary)
                            .frame(width: 24, alignment: .trailing)
                    }
                    VStack(alignment: .leading, spacing: 2) {
                        Text(song.displayTitle)
                            .font(.body)
                            .lineLimit(1)
                            .fontWeight(index == localPlayer.currentIndex ? .semibold : .regular)
                        Text(song.displayArtist)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }
                .swipeActions(edge: .trailing) {
                    Button(role: .destructive) {
                        localPlayer.remove(at: index)
                    } label: {
                        Label("Remove", systemImage: "minus.circle")
                    }
                }
            }
            .onMove { from, to in
                localPlayer.move(fromOffsets: from, toOffset: to)
            }
        }
        .environment(\.editMode, .constant(isEditingLocalQueue ? .active : .inactive))
    }

    // MARK: - Toolbar

    @ToolbarContentBuilder
    private var toolbarContent: some ToolbarContent {
        ToolbarItemGroup(placement: .topBarTrailing) {
            if !showTabs || selectedTab == .speaker {
                if !serverQueue.isEmpty {
                    Button {
                        Task { await shuffleServerQueue() }
                    } label: {
                        Image(systemName: "shuffle")
                    }

                    Button {
                        showSavePlaylist = true
                    } label: {
                        Image(systemName: "square.and.arrow.down")
                    }

                    Button(role: .destructive) {
                        Task { await clearServerQueue() }
                    } label: {
                        Image(systemName: "trash")
                    }
                }
            } else {
                if !localPlayer.songs.isEmpty {
                    Button {
                        isEditingLocalQueue.toggle()
                    } label: {
                        Text(isEditingLocalQueue ? "Done" : "Reorder")
                    }

                    Button {
                        localPlayer.shuffleQueue()
                    } label: {
                        Image(systemName: "shuffle")
                    }

                    Button {
                        showSavePlaylist = true
                    } label: {
                        Image(systemName: "square.and.arrow.down")
                    }

                    Button(role: .destructive) {
                        localPlayer.clearQueue()
                    } label: {
                        Image(systemName: "trash")
                    }
                }
            }
        }
    }

    // MARK: - Server queue actions

    private func loadServerQueue() async {
        guard let api = store.api else { return }
        isLoading = true
        defer { isLoading = false }
        do {
            serverQueue = try await api.getQueue()
            loadError = nil
        } catch {
            loadError = error.localizedDescription
            if !serverQueue.isEmpty {
                showMessage("Couldn't refresh the queue: \(error.localizedDescription)", seconds: 4)
            }
        }
    }

    private func shuffleServerQueue() async {
        guard let api = store.api else { return }
        do {
            try await api.shuffleQueue()
        } catch {
            showMessage("Couldn't shuffle: \(error.localizedDescription)", seconds: 4)
        }
        await loadServerQueue()
    }

    private func clearServerQueue() async {
        guard let api = store.api else { return }
        do {
            try await api.clearQueue()
            serverQueue = []
        } catch {
            showMessage("Couldn't clear the queue: \(error.localizedDescription)", seconds: 4)
        }
    }

    private func removeServerSong(at index: Int) async {
        guard index < serverQueue.count else { return }
        let removedSong = serverQueue.remove(at: index)
        if await reorderServerQueue() == false {
            serverQueue.insert(removedSong, at: index)
        }
    }

    /// Sends the queue's order to the speaker; on failure says so and returns false.
    private func reorderServerQueue() async -> Bool {
        guard let api = store.api else { return false }
        let paths = serverQueue.compactMap(\.path)
        do {
            try await api.updateQueue(songPaths: paths)
            return true
        } catch {
            showMessage("Couldn't update the queue: \(error.localizedDescription)", seconds: 4)
            return false
        }
    }

    private func saveAsPlaylist() async {
        let name = newPlaylistName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, let api = store.api else { return }
        let sourceSongs = (selectedTab == .device && !localPlayer.songs.isEmpty) ? localPlayer.songs : serverQueue
        let paths = sourceSongs.compactMap(\.path)
        guard !paths.isEmpty else { return }
        var failed = 0
        var lastError: Error?
        for path in paths {
            do {
                try await api.addSongToPlaylist(playlistName: name, songPath: path)
            } catch {
                failed += 1
                lastError = error
            }
        }
        newPlaylistName = ""
        if let lastError {
            let saved = paths.count - failed
            showMessage(
                saved == 0
                    ? "Couldn't save \(name): \(lastError.localizedDescription)"
                    : "Saved \(saved) of \(paths.count) songs to \(name)",
                seconds: 4
            )
        } else {
            showMessage("Saved \(name)")
        }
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
