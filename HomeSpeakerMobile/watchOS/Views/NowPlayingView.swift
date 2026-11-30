import SwiftUI

struct WatchNowPlayingView: View {
    @Environment(ConnectionStore.self) private var store
    @State private var status: PlayerStatus?
    @State private var confirmingRemove = false
    @State private var removing = false
    @State private var errorMessage: String?
    @State private var unreachable = false

    var body: some View {
        VStack(spacing: 8) {
            songInfo
            progressBar
            transportControls
            if let errorMessage {
                Text(errorMessage)
                    .font(.caption2)
                    .foregroundStyle(.red)
                    .multilineTextAlignment(.center)
                    .lineLimit(2)
            }
            playlistRemove
        }
        .padding(.horizontal, 4)
        .navigationTitle("Now Playing")
        .task {
            while !Task.isCancelled {
                await refresh()
                try? await Task.sleep(for: .seconds(3))
            }
        }
    }

    private var songInfo: some View {
        VStack(spacing: 4) {
            if let song = status?.currentSong {
                Text(song.displayTitle)
                    .font(.headline)
                    .multilineTextAlignment(.center)
                    .lineLimit(2)
                Text(song.displayArtist)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            } else if status?.stillPlaying == true {
                Text("Streaming")
                    .font(.headline)
            } else if status == nil && unreachable {
                Label("Can't reach speaker", systemImage: "wifi.exclamationmark")
                    .font(.caption)
                    .foregroundStyle(.orange)
            } else {
                Text("Not Playing")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
    }

    private var progressBar: some View {
        ProgressView(value: status?.percentComplete ?? 0)
            .progressViewStyle(.linear)
            .tint(.accentColor)
    }

    private var transportControls: some View {
        HStack(spacing: 16) {
            Button {
                Task { await control(.stop) }
            } label: {
                Image(systemName: "stop.fill")
                    .font(.title3)
            }
            .buttonStyle(.borderedProminent)
            .tint(.red.opacity(0.8))

            Button {
                Task {
                    if status?.isPlaying == true {
                        await control(.pause)
                    } else {
                        await control(.play)
                    }
                }
            } label: {
                Image(systemName: status?.isPlaying == true ? "pause.fill" : "play.fill")
                    .font(.title2)
            }
            .buttonStyle(.borderedProminent)

            Button {
                Task { await control(.skip) }
            } label: {
                Image(systemName: "forward.fill")
                    .font(.title3)
            }
            .buttonStyle(.borderedProminent)
            .tint(.secondary)
        }
    }

    /// While a playlist is playing: take this song out of it (and skip it), to prune the playlist from the wrist.
    @ViewBuilder
    private var playlistRemove: some View {
        if let playlist = status?.playingPlaylist {
            Button(role: .destructive) {
                confirmingRemove = true
            } label: {
                Label("Remove from \(playlist)", systemImage: "minus.circle")
                    .font(.caption2)
                    .lineLimit(1)
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .disabled(removing)
            .confirmationDialog(
                "Remove \(status?.currentSong?.displayTitle ?? "this song") from \(playlist)?",
                isPresented: $confirmingRemove,
                titleVisibility: .visible
            ) {
                Button("Remove & Skip", role: .destructive) {
                    Task { await removeFromPlaylist() }
                }
                Button("Keep", role: .cancel) {}
            }
        }
    }

    private func removeFromPlaylist() async {
        guard let api = store.api else { return }
        removing = true
        defer { removing = false }
        do {
            try await api.removePlayingSongFromPlaylist()
        } catch {
            showError("Couldn't remove: \(error.localizedDescription)")
        }
        await refresh()
    }

    private enum Control { case play, pause, stop, skip }

    private func control(_ action: Control) async {
        guard let api = store.api else { return }
        do {
            switch action {
            case .play: try await api.resume()
            case .pause: try await api.stop()
            case .stop: try await api.stop()
            case .skip: try await api.skipToNext()
            }
        } catch {
            showError(error.localizedDescription)
        }
        await refresh()
    }

    /// Background poll (every 3 s, so it retries by itself).
    private func refresh() async {
        guard let api = store.api else { return }
        do {
            status = try await api.getPlayerStatus()
            unreachable = false
        } catch {
            status = nil
            unreachable = true
        }
    }

    private func showError(_ text: String) {
        errorMessage = text
        Task {
            try? await Task.sleep(for: .seconds(4))
            if errorMessage == text { errorMessage = nil }
        }
    }
}
