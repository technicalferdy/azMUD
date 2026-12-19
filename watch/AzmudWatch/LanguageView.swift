import SwiftUI

/// The languages the character can speak: a tap switches (DSL's "speak <language>").
struct LanguageView: View {
    @EnvironmentObject private var phone: PhoneLink
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        List(phone.languages ?? [], id: \.self) { language in
            Button {
                phone.speak(language)
                dismiss()
            } label: {
                HStack {
                    Text(language.capitalized).foregroundStyle(Theme.text)
                    Spacer()
                    if language == phone.language { Image(systemName: "checkmark").foregroundStyle(Theme.gold) }
                }
            }
        }
        .navigationTitle("Language")
        .containerBackground(Theme.background, for: .navigation)
    }
}
