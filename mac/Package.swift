// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "Slick",
    platforms: [.macOS(.v13)],
    products: [.executable(name: "Slick", targets: ["Slick"])],
    targets: [
        .executableTarget(name: "Slick", resources: [
            .copy("Resources/Fonts"),
            .copy("Resources/QRExample.png")
        ])
    ]
)
