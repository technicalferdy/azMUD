import SwiftUI

/// Where you are, at the top of Commands: the room's name and its area on the map.
struct PlaceHeader: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        VStack(alignment: .leading, spacing: 1) {
            HStack(spacing: 4) {
                Image(systemName: "mappin.and.ellipse").font(.caption2).foregroundStyle(Theme.gold)
                Text(phone.room ?? "Not seen yet: tap look").font(.footnote.weight(.semibold)).foregroundStyle(Theme.text)
                    .lineLimit(2)
            }
            if let zone = phone.zone {
                Text(zone).font(.caption2).foregroundStyle(Theme.dim).lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.bottom, 2)
    }
}
