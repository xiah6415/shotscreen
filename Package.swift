// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "SuYanShot",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "SuYanShot", targets: ["SuYanShot"])],
    dependencies: [.package(url: "https://github.com/SDWebImage/libwebp-Xcode.git", exact: "1.6.0")],
    targets: [
        .target(name: "CWebPEncoder", dependencies: [.product(name: "libwebp", package: "libwebp-Xcode")]),
        .executableTarget(name: "SuYanShot", dependencies: ["CWebPEncoder"]),
        .testTarget(name: "SuYanShotTests", dependencies: ["SuYanShot"])
    ]
)
