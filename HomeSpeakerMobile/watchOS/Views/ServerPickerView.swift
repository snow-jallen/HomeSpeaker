import SwiftUI

struct WatchServerPickerView: View {
    @Environment(ConnectionStore.self) private var store
    @State private var showAdd = false
    @State private var addHost = ""
    @State private var addPort = "80"
    @State private var addName = ""
    @State private var deletingConnection: ServerConnection?

    var body: some View {
        NavigationStack {
            List {
                if store.connections.isEmpty {
                    Text("No servers")
                        .foregroundStyle(.secondary)
                } else {
                    ForEach(store.connections, id: \.id) { (conn: ServerConnection) in
                        Button {
                            store.select(conn)
                        } label: {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(conn.name)
                                        .font(.caption)
                                    Text(conn.host)
                                        .font(.caption2)
                                        .foregroundStyle(.secondary)
                                }
                                Spacer()
                                if store.selectedConnection?.id == conn.id {
                                    Image(systemName: "checkmark")
                                        .foregroundStyle(Color.accentColor)
                                        .imageScale(.small)
                                }
                            }
                        }
                        .swipeActions {
                            Button {
                                deletingConnection = conn
                            } label: {
                                Image(systemName: "trash")
                            }
                            .tint(.red)
                        }
                    }
                }

                Button("Add Server") {
                    showAdd = true
                }
                .foregroundStyle(Color.accentColor)
            }
            .navigationTitle("Servers")
            .sheet(isPresented: $showAdd) {
                addServerSheet
            }
            .confirmationDialog(
                "Remove Server?",
                isPresented: Binding(
                    get: { deletingConnection != nil },
                    set: { if !$0 { deletingConnection = nil } }
                ),
                titleVisibility: .visible,
                presenting: deletingConnection
            ) { conn in
                Button("Remove \(conn.name)", role: .destructive) {
                    store.remove(conn)
                }
                Button("Cancel", role: .cancel) {}
            }
        }
    }

    private var addServerSheet: some View {
        ScrollView {
            VStack(spacing: 8) {
                Text("Add Server")
                    .font(.headline)

                TextField("Name", text: $addName)

                TextField("Host", text: $addHost)
                    .autocorrectionDisabled()

                TextField("Port", text: $addPort)

                Button("Add") {
                    guard !addName.isEmpty, !addHost.isEmpty else { return }
                    store.add(ServerConnection(
                        name: addName,
                        host: addHost,
                        port: Int(addPort) ?? 80
                    ))
                    showAdd = false
                    addName = ""
                    addHost = ""
                    addPort = "80"
                }
                .buttonStyle(.borderedProminent)
                .disabled(addName.isEmpty || addHost.isEmpty)

                Button("Cancel") { showAdd = false }
                    .foregroundStyle(.secondary)
            }
            .padding()
        }
    }
}
