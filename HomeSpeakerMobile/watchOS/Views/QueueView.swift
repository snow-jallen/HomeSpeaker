import SwiftUI

struct WatchQueueView: View {
    @Environment(ConnectionStore.self) private var store
    @State private var queue: [Song] = []
    @State private var isLoading = false
    @State private var loadError: String?
    @State private var actionMessage: String?

    var body: some View {
        NavigationStack {
            Group {
                if isLoading && queue.isEmpty {
                    ProgressView()
                } else if let loadError, queue.isEmpty {
                    WatchLoadErrorView(message: loadError) {
                        Task { await load() }
                    }
                } else if queue.isEmpty {
                    Text("Queue empty")
                        .foregroundStyle(.secondary)
                } else {
                    List {
                        ForEach(Array(queue.enumerated()), id: \.offset) { index, song in
                            VStack(alignment: .leading, spacing: 2) {
                                Text(song.displayTitle)
                                    .font(.caption)
                                    .lineLimit(1)
                                Text(song.displayArtist)
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                            }
                        }
                    }
                }
            }
            .navigationTitle("Queue")
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button {
                        Task { await shuffle() }
                    } label: {
                        Image(systemName: "shuffle")
                    }
                }
            }
        }
        .overlay(alignment: .bottom) {
            if let msg = actionMessage {
                Text(msg)
                    .font(.caption2)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .background(.regularMaterial, in: Capsule())
                    .padding(.bottom, 4)
            }
        }
        .task { await load() }
    }

    private func load() async {
        guard let api = store.api else { return }
        isLoading = true
        defer { isLoading = false }
        do {
            queue = try await api.getQueue()
            loadError = nil
        } catch {
            loadError = error.localizedDescription
        }
    }

    private func shuffle() async {
        guard let api = store.api else { return }
        do {
            try await api.shuffleQueue()
        } catch {
            flash("Couldn't shuffle")
        }
        await load()
    }

    private func flash(_ msg: String) {
        withAnimation { actionMessage = msg }
        Task {
            try? await Task.sleep(for: .seconds(3))
            if actionMessage == msg {
                withAnimation { actionMessage = nil }
            }
        }
    }
}
